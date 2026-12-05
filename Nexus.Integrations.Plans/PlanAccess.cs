using NexusCore.Application.Editions;

namespace Nexus.Integrations.Plans;

/// <summary>The commercial features a plan can include. Everything else a host runs is not decided by the plan.</summary>
public static class PlanFeatures
{
    public static readonly IReadOnlyList<string> Sellable =
    [
        CommercialFeature.ExecutiveDashboard, CommercialFeature.TaskPlanning, CommercialFeature.AuditTrail, CommercialFeature.TeamCapacity,
        CommercialFeature.DeadlineExtensions, CommercialFeature.TaskPool, CommercialFeature.PerformanceReport, CommercialFeature.Escalation,
        CommercialFeature.Okr, CommercialFeature.PendingStatus, CommercialFeature.Automation, CommercialFeature.Webhooks,
    ];

    /// <summary>What the middle plan includes: planning and the manager's views, not the heavy governance features.</summary>
    public static readonly IReadOnlyList<string> Professional =
    [
        CommercialFeature.TaskPlanning, CommercialFeature.DeadlineExtensions, CommercialFeature.TaskPool,
        CommercialFeature.ExecutiveDashboard, CommercialFeature.TeamCapacity, CommercialFeature.PerformanceReport, CommercialFeature.Escalation,
    ];

    public static IReadOnlyList<string> Parse(string? csv) =>
        (csv ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(Sellable.Contains).Distinct().ToList();

    public static string Join(IEnumerable<string> features) => string.Join(',', features.Where(Sellable.Contains).Distinct());
}

public enum PlanStatus
{
    /// <summary>No subscription: the organization keeps every feature the host runs.</summary>
    Legacy = 0,
    Active = 1,
    Trial = 2,

    /// <summary>Past its end but inside the grace days: everything still works, with a warning.</summary>
    Grace = 3,

    /// <summary>Past the grace days: the organization can read but not change its work.</summary>
    ReadOnly = 4,
}

/// <summary>An organization's plan as the gate sees it. <see cref="Features"/> is null for a legacy organization (all).</summary>
public sealed record PlanState(
    PlanStatus Status, string? PlanCode, string? PlanName, bool IsTrial, DateOnly? StartsOn, DateOnly? ValidUntil, DateOnly? GraceEndsOn,
    int? DaysLeft, IReadOnlySet<string>? Features)
{
    public static readonly PlanState Legacy = new(PlanStatus.Legacy, null, null, false, null, null, null, null, null);
}

public static class PlanAccess
{
    public const int GraceDays = 7;
    public const int TrialDays = 14;
    public const string ItemKey = "nexus.plan-state";

    public static PlanState Compute(Subscription? subscription, Plan? plan, DateOnly today)
    {
        if (subscription is null || plan is null)
        {
            return PlanState.Legacy;
        }

        var features = PlanFeatures.Parse(plan.FeaturesCsv).ToHashSet(StringComparer.Ordinal);
        DateOnly? graceEnds = subscription.ValidUntil?.AddDays(GraceDays);
        int? daysLeft = subscription.ValidUntil is { } until ? until.DayNumber - today.DayNumber : null;
        var status =
            subscription.ValidUntil is null ? (subscription.IsTrial ? PlanStatus.Trial : PlanStatus.Active)
            : today <= subscription.ValidUntil ? (subscription.IsTrial ? PlanStatus.Trial : PlanStatus.Active)
            : today <= graceEnds ? PlanStatus.Grace
            : PlanStatus.ReadOnly;
        // Past the grace days nothing sold is on any more: the organization falls back to the basics and can only read.
        return new PlanState(status, plan.Code, plan.Name, subscription.IsTrial, subscription.StartsOn, subscription.ValidUntil, graceEnds, daysLeft,
            status == PlanStatus.ReadOnly ? new HashSet<string>() : features);
    }

    /// <summary>A feature the plan does not decide (not sellable) or one the organization's plan includes.</summary>
    public static bool Allows(PlanState? state, string feature) =>
        state is null || state.Features is null || !PlanFeatures.Sellable.Contains(feature) || state.Features.Contains(feature);
}

/// <summary>Which request paths belong to which sellable feature, and which writes stay open when an organization is read-only.</summary>
public static class PlanRoutes
{
    private static readonly (string Prefix, string Feature)[] Features =
    [
        ("/api/task-management/insights/overview", CommercialFeature.ExecutiveDashboard),
        ("/api/task-management/insights/dependency-graph", CommercialFeature.TaskPlanning),
        ("/api/task-management/insights/changes", CommercialFeature.AuditTrail),
        ("/api/team-capacity", CommercialFeature.TeamCapacity),
        ("/api/team-performance", CommercialFeature.PerformanceReport),
        ("/api/team-attention", CommercialFeature.Escalation),
        ("/api/deadline-extensions", CommercialFeature.DeadlineExtensions),
        ("/api/task-pool", CommercialFeature.TaskPool),
        ("/api/okr", CommercialFeature.Okr),
        ("/api/task-management/webhooks", CommercialFeature.Webhooks),
        ("/api/task-management/automation", CommercialFeature.Automation),
    ];

    /// <summary>Read-only organizations cannot change work under these.</summary>
    private static readonly string[] WorkPrefixes = ["/api/task-management", "/api/deadline-extensions", "/api/task-pool", "/api/okr"];

    private static readonly string[] AlwaysWritable = ["/api/task-management/membership", "/api/plans"];

    public static string? FeatureFor(string? path)
    {
        foreach (var (prefix, feature) in Features)
        {
            if (path is not null && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return feature;
        }

        return null;
    }

    public static bool IsWrite(string method) =>
        HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method);

    /// <summary>Whether a request that changes something is refused to a read-only organization.</summary>
    public static bool BlockedWhenReadOnly(string method, string? path)
    {
        if (path is null || !IsWrite(method)) return false;
        if (AlwaysWritable.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase))) return false;
        // The board loads its cards with a POST that only reads.
        if (path.EndsWith("/board-details", StringComparison.OrdinalIgnoreCase)) return false;
        return WorkPrefixes.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }
}
