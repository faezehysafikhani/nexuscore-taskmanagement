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
        // The database picks the user's due actions (ids only, nothing tracked) instead of every action of the organization being loaded to count a few.
        var due = await actionRepository.ListDueIdsForResponsibleAsync(tenantId, userId, today, cancellationToken);
        if (due.Count == 0)
        {
            return 0;
        }

        var waiting = (await submissionRepository.ListByActionsAsync(due, cancellationToken))
            .Where(submission => submission.ApprovalStatus == ApprovalStatus.PendingApproval)
            .Select(submission => submission.ActionId)
            .ToHashSet();

        return due.Count(id => !waiting.Contains(id));
    }
}
