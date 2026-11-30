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
        var activities = await activityRepository.ListAssignedLeavesAsync(tenantId, userId, cancellationToken);
        var due = activities
            .Where(activity => activity.ActualProgress == 0 || (activity.EndDate < today && activity.ActualProgress < 100))
            .ToList();
        if (due.Count == 0)
        {
            return 0;
        }

        var approvedProjects = new HashSet<Guid>();
        foreach (var projectId in due.Select(activity => activity.ProjectId).Distinct())
        {
            var project = await projectRepository.GetByIdAsync(projectId, cancellationToken);
            if (project is not null && project.TenantId == tenantId && project.ApprovalStatus == ApprovalStatus.Approved)
            {
                approvedProjects.Add(projectId);
            }
        }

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
