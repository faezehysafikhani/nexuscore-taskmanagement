using NexusCore.SharedKernel.Domain;

namespace Nexus.ProjectManagement.Waterfall.Domain;

/// <summary>Stored as its integer value; never renumber.</summary>
public enum ScheduleRevisionStatus
{
    /// <summary>Saved and with the approvers: the project's schedule is locked until it is decided.</summary>
    Pending = 0,

    /// <summary>Its changes are part of the project's schedule (decided by the approvers, or saved at once when no approval is required).</summary>
    Applied = 1,

    /// <summary>An approver refused it; the schedule is as it was before and the proposal stays for whoever wants to correct and send it again.</summary>
    Rejected = 2,

    /// <summary>Approved, but its changes could not be applied (nothing of them was); the schedule is as it was.</summary>
    Failed = 3
}

/// <summary>
/// One save of a project's schedule: every change the user made since they opened it (activities added, changed, removed, their
/// parents, order and predecessor links), kept together as one unit. With an approval chain configured for the project's schedule it
/// stays <see cref="ScheduleRevisionStatus.Pending"/> - the project's activities are NOT touched - until the approvers decide, then
/// all of it is applied in one transaction; without a chain it is applied at once and kept here as the record of that save.
/// </summary>
public sealed class ScheduleRevision : AuditableEntity<Guid>
{
    private ScheduleRevision() : base(Guid.Empty)
    {
        BaseVersion = string.Empty;
        PayloadJson = "{}";
    }

    public ScheduleRevision(
        Guid id, Guid tenantId, Guid projectId, Guid? submittedByUserId, string baseVersion, string payloadJson,
        int addedCount, int changedCount, int removedCount) : base(id)
    {
        TenantId = tenantId;
        ProjectId = projectId;
        SubmittedByUserId = submittedByUserId;
        BaseVersion = baseVersion;
        PayloadJson = payloadJson;
        AddedCount = addedCount;
        ChangedCount = changedCount;
        RemovedCount = removedCount;
        Status = ScheduleRevisionStatus.Pending;
    }

    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid? SubmittedByUserId { get; private set; }

    /// <summary>The state of the schedule the change was made on (<see cref="Nexus.ProjectManagement.Waterfall.Application.ScheduleVersion"/>).</summary>
    public string BaseVersion { get; private set; }

    /// <summary>The change set exactly as sent (see ScheduleChangeSet).</summary>
    public string PayloadJson { get; private set; }

    public int AddedCount { get; private set; }
    public int ChangedCount { get; private set; }
    public int RemovedCount { get; private set; }

    public ScheduleRevisionStatus Status { get; private set; }

    /// <summary>The approver's comment on a refusal, or why an approved change set could not be applied.</summary>
    public string? DecisionComment { get; private set; }

    public DateTimeOffset? DecidedAtUtc { get; private set; }

    public void MarkApplied(DateTimeOffset now)
    {
        Status = ScheduleRevisionStatus.Applied;
        DecidedAtUtc = now;
    }

    public void MarkRejected(string? comment, DateTimeOffset now)
    {
        Status = ScheduleRevisionStatus.Rejected;
        DecisionComment = Trim(comment);
        DecidedAtUtc = now;
    }

    public void MarkFailed(string reason, DateTimeOffset now)
    {
        Status = ScheduleRevisionStatus.Failed;
        DecisionComment = Trim(reason);
        DecidedAtUtc = now;
    }

    private static string? Trim(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim()[..Math.Min(text.Trim().Length, 2000)];
}
