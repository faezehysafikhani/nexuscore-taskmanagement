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
        var tasks = await taskRepository.ListAssignedAsync(tenantId, userId, cancellationToken);
        var due = tasks
            .Where(task => task.Status == AgileTaskStatus.ToDo || (task.DueDate < today && task.Status != AgileTaskStatus.Done))
            .ToList();
        if (due.Count == 0)
        {
            return 0;
        }

        var approvedProjects = new HashSet<Guid>();
        foreach (var projectId in due.Select(task => task.ProjectId).Distinct())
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
            .Select(submission => submission.TaskId)
            .ToHashSet();

        return due.Count(task => approvedProjects.Contains(task.ProjectId) && !waiting.Contains(task.Id));
    }
}
