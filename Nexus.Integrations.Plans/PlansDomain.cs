namespace Nexus.Integrations.Plans;

/// <summary>A plan on sale: limits, features and prices. Admin-edited data, not code.</summary>
public sealed class Plan
{
    public Guid Id { get; set; }

    /// <summary>Stable key, e.g. "basic".</summary>
    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal MonthlyPrice { get; set; }
    public decimal YearlyPrice { get; set; }
    public int? MaxUsers { get; set; }
    public int? MaxStorageMb { get; set; }

    /// <summary>The sellable features of the plan, comma separated (see <see cref="PlanFeatures"/>).</summary>
    public string FeaturesCsv { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    /// <summary>Shown to organizations choosing a plan; the trial plan is not.</summary>
    public bool IsPublic { get; set; } = true;

    public int SortOrder { get; set; }
}

/// <summary>An organization's plan and how long it lasts. One row per tenant; a tenant with none keeps every feature (legacy).</summary>
public sealed class Subscription
{
    public Guid TenantId { get; set; }
    public Guid PlanId { get; set; }
    public DateOnly StartsOn { get; set; }

    /// <summary>The last day of the paid period; null = no end.</summary>
    public DateOnly? ValidUntil { get; set; }

    public bool IsTrial { get; set; }

    /// <summary>When the organization had its trial: one per organization.</summary>
    public DateOnly? TrialUsedOn { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }
}
