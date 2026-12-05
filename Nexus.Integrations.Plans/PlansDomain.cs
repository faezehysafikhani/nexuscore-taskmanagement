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

public enum OrderStatus
{
    /// <summary>Placed by the organization, waiting for the seller (payment is checked by hand until online payment exists).</summary>
    Pending = 0,

    /// <summary>The seller approved it: the plan is active.</summary>
    Approved = 1,
    Rejected = 2,

    /// <summary>The organization took it back before the seller decided.</summary>
    Cancelled = 3,
}

/// <summary>An organization's order for a plan. The price is fixed when it is placed.</summary>
public sealed class PlanOrder
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PlanId { get; set; }

    /// <summary>Kept so the order still reads right if the plan is renamed or removed.</summary>
    public string PlanCode { get; set; } = string.Empty;
    public string PlanName { get; set; } = string.Empty;
    public int Months { get; set; }
    public decimal Subtotal { get; set; }
    public decimal TaxPercent { get; set; }
    public decimal Tax { get; set; }
    public decimal Total { get; set; }

    /// <summary>What the organization wrote with the order (a payment reference, a phone number).</summary>
    public string? Reference { get; set; }
    public OrderStatus Status { get; set; }
    public Guid RequestedByUserId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public Guid? DecidedByUserId { get; set; }
    public DateTimeOffset? DecidedAtUtc { get; set; }
    public string? DecisionNote { get; set; }
}
