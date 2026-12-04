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

public enum ObjectiveStatus { Active = 0, Closed = 1 }
public enum KeyResultKind { Metric = 0, Tasks = 1 }

/// <summary>An objective of a period (OKR): what the organization or a person wants to reach, measured by its key results.</summary>
public sealed class Objective
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public Guid OwnerUserId { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public ObjectiveStatus Status { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>A measurable result of an objective: a number moving from Start to Target, or the share of linked tasks that are done.</summary>
public sealed class KeyResult
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ObjectiveId { get; set; }
    public string Title { get; set; } = "";
    public KeyResultKind Kind { get; set; }
    public double StartValue { get; set; }
    public double TargetValue { get; set; }
    public double CurrentValue { get; set; }
    public string? Unit { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

public sealed class KeyResultTask
{
    public Guid KeyResultId { get; set; }
    public Guid TaskId { get; set; }
    public Guid TenantId { get; set; }
}

public sealed class KeyResultCheckIn
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid KeyResultId { get; set; }
    public double Value { get; set; }
    public string? Note { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset AtUtc { get; set; }
}
