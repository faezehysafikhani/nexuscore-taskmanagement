using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Nexus.Integrations.Plans;

/// <summary>
/// Each organization's plan as the gate reads it on every request: loaded from the database at most every half minute
/// (and at once after a change made here). When the database cannot be read the last known answer stays; with none,
/// the organization is treated as legacy rather than locked out.
/// </summary>
public sealed class PlanStateStore(IServiceScopeFactory scopes, TimeProvider clock, ILogger<PlanStateStore> logger)
{
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset LoadedAt, PlanState State)> _cache = new();

    public void Invalidate(Guid tenantId) => _cache.TryRemove(tenantId, out _);

    public async Task<PlanState> GetAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (_cache.TryGetValue(tenantId, out var known) && now - known.LoadedAt < Fresh)
        {
            return known.State;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PlansDbContext>();
            var state = await LoadAsync(db, tenantId, DateOnly.FromDateTime(now.UtcDateTime), cancellationToken);
            _cache[tenantId] = (now, state);
            return state;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Reading the plan of organization {TenantId} failed; using the last known answer.", tenantId);
            return known.State ?? PlanState.Legacy;
        }
    }

    public static async Task<PlanState> LoadAsync(PlansDbContext db, Guid tenantId, DateOnly today, CancellationToken cancellationToken)
    {
        var subscription = await db.Subscriptions.AsNoTracking().FirstOrDefaultAsync(s => s.TenantId == tenantId, cancellationToken);
        var plan = subscription is null ? null : await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Id == subscription.PlanId, cancellationToken);
        return PlanAccess.Compute(subscription, plan, today);
    }
}
