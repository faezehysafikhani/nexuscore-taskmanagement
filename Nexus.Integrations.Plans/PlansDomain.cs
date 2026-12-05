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

    /// <summary>What is left of the plan the organization pays for now, taken off when it moves to another plan.</summary>
    public decimal Credit { get; set; }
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

public enum PaymentStatus { Started = 0, Succeeded = 1, Failed = 2 }

/// <summary>One attempt to pay an order online. Only one attempt of an order can succeed: the order is taken with a conditional update.</summary>
public sealed class PlanPayment
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public Guid TenantId { get; set; }
    public decimal Amount { get; set; }

    /// <summary>"sandbox" while there is no real gateway.</summary>
    public string Gateway { get; set; } = string.Empty;
    public PaymentStatus Status { get; set; }
    public Guid StartedByUserId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
}

/// <summary>The invoice of an approved order: one per order, numbered in sequence, with the tax shown apart.</summary>
public sealed class PlanInvoice
{
    public Guid Id { get; set; }

    /// <summary>"INV-2026-00001".</summary>
    public string Number { get; set; } = string.Empty;
    public Guid OrderId { get; set; }
    public Guid TenantId { get; set; }
    public string PlanName { get; set; } = string.Empty;
    public int Months { get; set; }
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public decimal Subtotal { get; set; }
    public decimal Credit { get; set; }
    public decimal TaxPercent { get; set; }
    public decimal Tax { get; set; }
    public decimal Total { get; set; }

    /// <summary>"online" (paid through the gateway) or "manual" (the seller approved it).</summary>
    public string PaidBy { get; set; } = string.Empty;
    public DateTimeOffset IssuedAtUtc { get; set; }
}

/// <summary>A request to buy or try a plan, sent from the plans page before signing in. The seller reads it and creates the organization.</summary>
public sealed class PlanLead
{
    public Guid Id { get; set; }
    public string Organization { get; set; } = string.Empty;
    public string ContactName { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? PlanCode { get; set; }
    public bool WantsTrial { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }

    /// <summary>The seller has dealt with it.</summary>
    public bool Handled { get; set; }
}
