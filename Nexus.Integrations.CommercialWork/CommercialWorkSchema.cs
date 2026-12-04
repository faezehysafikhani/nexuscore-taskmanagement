using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Nexus.Integrations.CommercialWork;

/// <summary>
/// Creates the commercial edition's tables when the host starts: idempotent, additive, and only for the features the host
/// runs. Registered only by the commercial host, so no other host ever creates them.
/// </summary>
public static class CommercialWorkSchema
{
    public const string ExtensionsSql = """
        IF SCHEMA_ID(N'commercial_work') IS NULL EXEC(N'CREATE SCHEMA [commercial_work]');
        IF OBJECT_ID(N'[commercial_work].[DeadlineExtensionRequests]') IS NULL
        BEGIN
            CREATE TABLE [commercial_work].[DeadlineExtensionRequests] (
                [Id] uniqueidentifier NOT NULL,
                [TenantId] uniqueidentifier NOT NULL,
                [TaskId] uniqueidentifier NOT NULL,
                [RequestedByUserId] uniqueidentifier NOT NULL,
                [CurrentDueDate] date NOT NULL,
                [RequestedDueDate] date NOT NULL,
                [Reason] nvarchar(1000) NOT NULL,
                [Status] int NOT NULL,
                [DecidedByUserId] uniqueidentifier NULL,
                [ApprovedDueDate] date NULL,
                [DecisionNote] nvarchar(1000) NULL,
                [CreatedAtUtc] datetimeoffset NOT NULL,
                [DecidedAtUtc] datetimeoffset NULL,
                CONSTRAINT [PK_DeadlineExtensionRequests] PRIMARY KEY ([Id]));
            CREATE INDEX [IX_DeadlineExtensionRequests_TenantId_TaskId] ON [commercial_work].[DeadlineExtensionRequests] ([TenantId], [TaskId]);
            CREATE INDEX [IX_DeadlineExtensionRequests_TenantId_RequestedByUserId] ON [commercial_work].[DeadlineExtensionRequests] ([TenantId], [RequestedByUserId]);
            -- At most one open request per task, whatever the code does.
            CREATE UNIQUE INDEX [UX_DeadlineExtensionRequests_OnePendingPerTask] ON [commercial_work].[DeadlineExtensionRequests] ([TaskId]) WHERE [Status] = 0;
        END
        """;

    public const string PoolSql = """
        IF SCHEMA_ID(N'commercial_work') IS NULL EXEC(N'CREATE SCHEMA [commercial_work]');
        IF OBJECT_ID(N'[commercial_work].[PoolTasks]') IS NULL
        BEGIN
            CREATE TABLE [commercial_work].[PoolTasks] (
                [TaskId] uniqueidentifier NOT NULL,
                [TenantId] uniqueidentifier NOT NULL,
                [PostedByUserId] uniqueidentifier NOT NULL,
                [PostedAtUtc] datetimeoffset NOT NULL,
                [ClaimedByUserId] uniqueidentifier NULL,
                [ClaimedAtUtc] datetimeoffset NULL,
                CONSTRAINT [PK_PoolTasks] PRIMARY KEY ([TaskId]));
            CREATE INDEX [IX_PoolTasks_TenantId_ClaimedByUserId] ON [commercial_work].[PoolTasks] ([TenantId], [ClaimedByUserId]);
        END
        """;
}

public sealed class CommercialWorkSchemaPatcher(IServiceScopeFactory scopes, ILogger<CommercialWorkSchemaPatcher> logger, IReadOnlyList<(string Name, string Sql)> steps) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CommercialWorkDbContext>();
        if (!db.Database.IsSqlServer())
        {
            return;
        }

        foreach (var (name, sql) in steps)
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(sql, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Commercial work schema step {Step} failed; the features that need it will not work until the database is fixed.", name);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
