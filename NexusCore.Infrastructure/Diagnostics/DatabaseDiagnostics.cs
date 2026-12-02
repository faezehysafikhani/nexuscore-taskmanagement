using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace NexusCore.Infrastructure.Diagnostics;

/// <summary>
/// Diagnostics:Database - how much database work each HTTP request causes. Off by default: while it is off nothing is subscribed
/// and nothing is measured, so it costs nothing in production. Turn it on (Diagnostics__Database__Enabled=true) to find the request
/// that does too much; turn it off again afterwards.
/// </summary>
public sealed class DatabaseDiagnosticsOptions
{
    public const string SectionName = "Diagnostics:Database";

    public bool Enabled { get; set; }

    /// <summary>Adds a <c>Server-Timing: db;dur=..</c> header (and the counts as its description) so the browser's network panel shows it too.</summary>
    public bool ServerTimingHeader { get; set; }

    /// <summary>A request that runs the same statement with the same values more than once is logged as a warning with the statement's text (never its values).</summary>
    public bool WarnOnDuplicates { get; set; } = true;
}

/// <summary>What one request did to the database. Filled from EF Core's own diagnostic events; the numbers are per HTTP request.</summary>
public sealed class DatabaseRequestStats
{
    private readonly object gate = new();
    private readonly Dictionary<string, int> contexts = new();
    private readonly Dictionary<int, (int Count, string Text)> fingerprints = new();
    private int sql, opens, closes, saves, emptySaves, maxTracked;
    private long sqlTicks;

    public int Sql => sql;
    public TimeSpan SqlTime => TimeSpan.FromTicks(sqlTicks);
    public int Opens => opens;
    public int Closes => closes;
    public int SaveChanges => saves;
    public int EmptySaveChanges => emptySaves;
    public int MaxTracked => maxTracked;
    public int ContextCount { get { lock (gate) return contexts.Values.Sum(); } }
    public IReadOnlyDictionary<string, int> Contexts { get { lock (gate) return new Dictionary<string, int>(contexts); } }

    /// <summary>Statements that ran more than once with the same values (the repeats only).</summary>
    public int Duplicates { get { lock (gate) return fingerprints.Values.Sum(f => f.Count - 1); } }
    public IReadOnlyList<string> DuplicateStatements { get { lock (gate) return fingerprints.Values.Where(f => f.Count > 1).Select(f => $"{f.Count}x {f.Text}").ToList(); } }

    /// <summary>The state when the request left authentication and authorization (what runs before the endpoint itself).</summary>
    public int PreEndpointSql { get; internal set; } = -1;
    public TimeSpan PreEndpointTime { get; internal set; }
    public TimeSpan PreEndpointSqlTime { get; internal set; }

    internal void Command(DbContext? context, System.Data.Common.DbCommand command, TimeSpan duration)
    {
        Interlocked.Increment(ref sql);
        Interlocked.Add(ref sqlTicks, duration.Ticks);
        // The text is the statement with parameter NAMES only; the values are folded into a hash and never kept.
        var hash = new HashCode();
        hash.Add(command.CommandText);
        foreach (System.Data.Common.DbParameter parameter in command.Parameters)
        {
            hash.Add(parameter.Value?.ToString());
        }

        var key = hash.ToHashCode();
        lock (gate)
        {
            fingerprints[key] = fingerprints.TryGetValue(key, out var seen)
                ? (seen.Count + 1, seen.Text)
                : (1, Shorten(command.CommandText));
        }

        Observe(context);
    }

    internal void Opened() => Interlocked.Increment(ref opens);

    internal void Closed(DbContext? context)
    {
        Interlocked.Increment(ref closes);
        Observe(context);
    }

    internal void Context(DbContext? context)
    {
        var name = context?.GetType().Name ?? "unknown";
        lock (gate)
        {
            contexts[name] = contexts.TryGetValue(name, out var n) ? n + 1 : 1;
        }
    }

    internal void Saved(int entities, DbContext? context)
    {
        Interlocked.Increment(ref saves);
        if (entities == 0)
        {
            Interlocked.Increment(ref emptySaves);
        }

        Observe(context);
    }

    /// <summary>The number of entities one context is tracking (the highest seen in the request). Read from the state manager, which never runs DetectChanges.</summary>
    private void Observe(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        try
        {
#pragma warning disable EF1001 // Internal EF Core API: the only way to count tracked entities without DetectChanges.
            var tracked = ((IInfrastructure<IServiceProvider>)context).Instance.GetService<Microsoft.EntityFrameworkCore.ChangeTracking.Internal.IStateManager>()?.Count ?? 0;
#pragma warning restore EF1001
            int current;
            while (tracked > (current = Volatile.Read(ref maxTracked)) && Interlocked.CompareExchange(ref maxTracked, tracked, current) != current)
            {
            }
        }
        catch (ObjectDisposedException)
        {
            // A context that is already gone has nothing left to count.
        }
    }

    private static string Shorten(string text)
    {
        var flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= 160 ? flat : flat[..160] + "...";
    }
}

/// <summary>
/// Listens to EF Core's diagnostic events (all DbContexts of the process, no per-context registration) and adds them to the
/// request that is running. A command that runs outside a request (a background service) is simply not counted.
/// </summary>
internal sealed class EfDiagnosticsListener : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
{
    internal static readonly AsyncLocal<DatabaseRequestStats?> Current = new();
    private static int started;

    public static void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 0)
        {
            DiagnosticListener.AllListeners.Subscribe(new EfDiagnosticsListener());
        }
    }

    public void OnNext(DiagnosticListener listener)
    {
        if (listener.Name == "Microsoft.EntityFrameworkCore")
        {
            listener.Subscribe(this, static name =>
                name.EndsWith(".CommandExecuted", StringComparison.Ordinal) || name.EndsWith(".ConnectionOpened", StringComparison.Ordinal)
                || name.EndsWith(".ConnectionClosed", StringComparison.Ordinal) || name.EndsWith(".ContextInitialized", StringComparison.Ordinal)
                || name.EndsWith(".SaveChangesCompleted", StringComparison.Ordinal));
        }
    }

    public void OnNext(KeyValuePair<string, object?> evt)
    {
        var stats = Current.Value;
        if (stats is null)
        {
            return;
        }

        switch (evt.Value)
        {
            case CommandExecutedEventData command:
                stats.Command(command.Context, command.Command, command.Duration);
                break;
            case ConnectionEndEventData ended when evt.Key.EndsWith(".ConnectionOpened", StringComparison.Ordinal):
                stats.Opened();
                break;
            case ConnectionEndEventData ended:
                stats.Closed(ended.Context);
                break;
            case ContextInitializedEventData initialized:
                stats.Context(initialized.Context);
                break;
            case SaveChangesCompletedEventData saved:
                stats.Saved(saved.EntitiesSavedCount, saved.Context);
                break;
        }
    }

    public void OnError(Exception error) { }
    public void OnCompleted() { }
}

public static class DatabaseDiagnosticsExtensions
{
    public static IServiceCollection AddDatabaseDiagnostics(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<DatabaseDiagnosticsOptions>(configuration.GetSection(DatabaseDiagnosticsOptions.SectionName));
        return services;
    }

    /// <summary>Put FIRST in the pipeline. Does nothing (adds no middleware) unless Diagnostics:Database:Enabled is true.</summary>
    public static WebApplication UseDatabaseDiagnostics(this WebApplication app)
    {
        var options = new DatabaseDiagnosticsOptions();
        app.Configuration.GetSection(DatabaseDiagnosticsOptions.SectionName).Bind(options);
        if (!options.Enabled)
        {
            return app;
        }

        EfDiagnosticsListener.Start();
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Nexus.DatabaseDiagnostics");
        app.Use(async (context, next) =>
        {
            var stats = new DatabaseRequestStats();
            EfDiagnosticsListener.Current.Value = stats;
            var clock = Stopwatch.StartNew();
            if (options.ServerTimingHeader)
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.Append("Server-Timing", $"db;dur={stats.SqlTime.TotalMilliseconds:0.#};desc=\"sql={stats.Sql} opens={stats.Opens} ctx={stats.ContextCount}\"");
                    return Task.CompletedTask;
                });
            }

            context.Items[typeof(DatabaseRequestStats)] = stats;
            context.Items[typeof(Stopwatch)] = clock;
            try
            {
                await next();
            }
            finally
            {
                var kinds = string.Join(",", stats.Contexts.OrderByDescending(c => c.Value).Select(c => $"{c.Key.Replace("DbContext", "")}x{c.Value}"));
                // The path only (never the query string: it can carry a token or a search text).
                logger.LogInformation(
                    "DB {Method} {Path} -> {Status} in {TotalMs} ms: sql={Sql} (db {SqlMs} ms) opens={Opens} closes={Closes} contexts={Contexts} [{Kinds}] saves={Saves} (empty {EmptySaves}) tracked<={Tracked} repeated={Repeated}; before the endpoint: {PreMs} ms, sql={PreSql} (db {PreSqlMs} ms) trace={Trace}",
                    context.Request.Method, context.Request.Path.Value, context.Response.StatusCode, clock.ElapsedMilliseconds,
                    stats.Sql, Math.Round(stats.SqlTime.TotalMilliseconds), stats.Opens, stats.Closes, stats.ContextCount, kinds,
                    stats.SaveChanges, stats.EmptySaveChanges, stats.MaxTracked, stats.Duplicates,
                    stats.PreEndpointSql < 0 ? "-" : Math.Round(stats.PreEndpointTime.TotalMilliseconds).ToString(), stats.PreEndpointSql < 0 ? "-" : stats.PreEndpointSql.ToString(),
                    Math.Round(stats.PreEndpointSqlTime.TotalMilliseconds), context.TraceIdentifier);
                if (options.WarnOnDuplicates && stats.Duplicates > 0)
                {
                    foreach (var statement in stats.DuplicateStatements)
                    {
                        logger.LogWarning("DB repeated statement in {Path} (trace {Trace}): {Statement}", context.Request.Path.Value, context.TraceIdentifier, statement);
                    }
                }
            }
        });
        return app;
    }

    /// <summary>Put right after UseAuthorization: notes how much time and database work happened before the endpoint ran.</summary>
    public static WebApplication UseDatabaseDiagnosticsEndpointMarker(this WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>($"{DatabaseDiagnosticsOptions.SectionName}:Enabled"))
        {
            return app;
        }

        app.Use(async (context, next) =>
        {
            if (context.Items[typeof(DatabaseRequestStats)] is DatabaseRequestStats stats && context.Items[typeof(Stopwatch)] is Stopwatch clock)
            {
                stats.PreEndpointSql = stats.Sql;
                stats.PreEndpointTime = clock.Elapsed;
                stats.PreEndpointSqlTime = stats.SqlTime;
            }

            await next();
        });
        return app;
    }
}
