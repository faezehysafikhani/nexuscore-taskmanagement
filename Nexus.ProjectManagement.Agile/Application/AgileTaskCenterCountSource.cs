using Nexus.ProjectManagement.Agile.Domain;
using Nexus.ProjectManagement.Core.Application;
using NexusCore.Application.Approvals;

namespace Nexus.ProjectManagement.Agile.Application;

/// <summary>
/// The agile part of the task centre's number: the user's tasks in approved projects that are new (to do) or overdue (past their due
/// date and not done), leaving out those with a status request waiting for approval.
/// </summary>
public sealed class AgileTaskCenterCountSource(
    IAgileTaskRepository taskRepository,
    IAgileTaskStatusSubmissionRepository submissionRepository,
    IProjectRepository projectRepository) : ITaskCenterCountSource
{
    public async Task<int> CountAsync(Guid tenantId, Guid userId, DateOnly today, CancellationToken cancellationToken)
    {
        // The database picks the due tasks (ids only, nothing tracked), and the approved projects among theirs are found in ONE query
        // (this used to read every project of them one by one, whole and tracked).
        var due = await taskRepository.ListDueAsync(tenantId, userId, today, cancellationToken);
        if (due.Count == 0)
        {
            return 0;
        }

        var approvedProjects = await projectRepository.ListApprovedIdsAsync(tenantId, due.Select(task => task.ProjectId).Distinct().ToList(), cancellationToken);

        if (approvedProjects.Count == 0)
        {
            return 0;
        }

        var waiting = (await submissionRepository.ListByProjectsAsync(approvedProjects, cancellationToken))
            .Where(submission => submission.ApprovalStatus == ApprovalStatus.PendingApproval)
            .Select(submission => submission.TaskId)
            .ToHashSet();

        return due.Count(task => approvedProjects.Contains(task.ProjectId) && !waiting.Contains(task.Id));
    }
}
