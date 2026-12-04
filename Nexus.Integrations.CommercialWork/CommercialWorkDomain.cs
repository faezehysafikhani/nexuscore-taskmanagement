namespace Nexus.Integrations.CommercialWork;

public enum ExtensionStatus { Pending = 0, Approved = 1, Rejected = 2, Cancelled = 3 }

/// <summary>A responsible person's request for a later due date, decided by whoever created the task.</summary>
public sealed class DeadlineExtensionRequest
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid TaskId { get; set; }
    public Guid RequestedByUserId { get; set; }
    public DateOnly CurrentDueDate { get; set; }
    public DateOnly RequestedDueDate { get; set; }
    public string Reason { get; set; } = "";
    public ExtensionStatus Status { get; set; }
    public Guid? DecidedByUserId { get; set; }
    public DateOnly? ApprovedDueDate { get; set; }
    public string? DecisionNote { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? DecidedAtUtc { get; set; }
}

/// <summary>A task its creator put up for anyone with free hands; whoever claims it first becomes its only responsible person.</summary>
public sealed class PoolTask
{
    public Guid TaskId { get; set; }
    public Guid TenantId { get; set; }
    public Guid PostedByUserId { get; set; }
    public DateTimeOffset PostedAtUtc { get; set; }
    public Guid? ClaimedByUserId { get; set; }
    public DateTimeOffset? ClaimedAtUtc { get; set; }
}
