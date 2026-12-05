using NexusCore.Application.Approvals;
using Nexus.ProjectManagement.Progress.Permissions;

namespace Nexus.ProjectManagement.Progress.Application;

/// <summary>Status reports (ProgressUpdate) and reasons for delay (DelayReason).</summary>
public sealed class ProgressSubjectLocator(IProgressRepository updates, IDelayReasonRepository reasons) : IApprovalSubjectLocator
{
    public bool Handles(string subjectType) => subjectType is "ProgressUpdate" or "DelayReason";

    public async Task<ApprovalSubjectLocation?> LocateAsync(string subjectType, Guid subjectId, CancellationToken cancellationToken) =>
        subjectType == "ProgressUpdate"
            ? await updates.GetByIdAsync(subjectId, cancellationToken) is { } update ? new ApprovalSubjectLocation(update.ProjectId, ProgressPermissions.View) : null
            : await reasons.GetByIdAsync(subjectId, cancellationToken) is { } reason ? new ApprovalSubjectLocation(reason.ProjectId, DelayReasonPermissions.View) : null;
}
