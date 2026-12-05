using NexusCore.Application.Approvals;
using Nexus.ProjectManagement.Waterfall.Permissions;

namespace Nexus.ProjectManagement.Waterfall.Application;

/// <summary>One saved change set of a project's schedule (the unit the schedule's approval decides).</summary>
public sealed class WaterfallSubjectLocator(IScheduleRevisionRepository revisions) : IApprovalSubjectLocator
{
    public bool Handles(string subjectType) => subjectType == "ProjectSchedule";

    public async Task<ApprovalSubjectLocation?> LocateAsync(string subjectType, Guid subjectId, CancellationToken cancellationToken) =>
        await revisions.GetByIdAsync(subjectId, cancellationToken) is { } revision ? new ApprovalSubjectLocation(revision.ProjectId, WaterfallPermissions.View) : null;
}
