using Nexus.Actions.Application;
using Nexus.Actions.Domain;
using Nexus.ProjectManagement.Core.Application;
using NexusCore.Application.Approvals;

namespace Nexus.Portfolio.Application;

/// <summary>
/// The actions part of the task centre's number: the actions the user is responsible for that are new (open) or overdue (past their end
/// and not completed), leaving out those with a status request waiting for approval. It lives here because Portfolio already knows both
/// Core and Actions, and Actions must not depend on Core.
/// </summary>
public sealed class ActionTaskCenterCountSource(
    IActionItemRepository actionRepository,
    IActionStatusSubmissionRepository submissionRepository) : ITaskCenterCountSource
{
    public async Task<int> CountAsync(Guid tenantId, Guid userId, DateOnly today, CancellationToken cancellationToken)
    {
        var due = (await actionRepository.ListAsync(tenantId, projectId: null, cancellationToken))
            .Where(action => action.ResponsibleUserId == userId)
            .Where(action => action.Status == ActionStatus.Open || (action.EndDate < today && action.Status != ActionStatus.Completed))
            .ToList();
        if (due.Count == 0)
        {
            return 0;
        }

        var waiting = (await submissionRepository.ListByActionsAsync(due.Select(action => action.Id).ToList(), cancellationToken))
            .Where(submission => submission.ApprovalStatus == ApprovalStatus.PendingApproval)
            .Select(submission => submission.ActionId)
            .ToHashSet();

        return due.Count(action => !waiting.Contains(action.Id));
    }
}
