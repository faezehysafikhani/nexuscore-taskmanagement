using Nexus.ProjectManagement.Core.Application;
using NexusCore.Application.Approvals;

namespace Nexus.ProjectManagement.Waterfall.Application;

/// <summary>
/// The waterfall part of the task centre's number: the user's activities without sub-activities in approved projects that are new
/// (no progress yet) or overdue (past their end and not finished), leaving out those with a progress report waiting for approval.
/// </summary>
public sealed class WaterfallTaskCenterCountSource(
    IActivityRepository activityRepository,
    IActivityProgressSubmissionRepository submissionRepository,
    IProjectRepository projectRepository) : ITaskCenterCountSource
{
    public async Task<int> CountAsync(Guid tenantId, Guid userId, DateOnly today, CancellationToken cancellationToken)
    {
        // The database picks the due activities (ids only, nothing tracked), and the approved projects among theirs are found in ONE query
        // (this used to read every project of them one by one, whole and tracked).
        var due = await activityRepository.ListDueLeavesAsync(tenantId, userId, today, cancellationToken);
        if (due.Count == 0)
        {
            return 0;
        }

        var approvedProjects = await projectRepository.ListApprovedIdsAsync(tenantId, due.Select(activity => activity.ProjectId).Distinct().ToList(), cancellationToken);

        if (approvedProjects.Count == 0)
        {
            return 0;
        }

        var waiting = (await submissionRepository.ListByProjectsAsync(approvedProjects, cancellationToken))
            .Where(submission => submission.ApprovalStatus == ApprovalStatus.PendingApproval)
            .Select(submission => submission.ActivityId)
            .ToHashSet();

        return due.Count(activity => approvedProjects.Contains(activity.ProjectId) && !waiting.Contains(activity.Id));
    }
}
