using Nexus.Actions.Domain;

namespace Nexus.Actions.Application;

public interface IActionItemRepository
{
    Task<ActionItem?> GetByIdAsync(Guid id, CancellationToken cancellationToken);
    Task<IReadOnlyList<ActionItem>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken);
    Task AddAsync(ActionItem action, CancellationToken cancellationToken);
    /// <summary>How many actions the scope sees, by status - counted by the database, no action is loaded. Unsupported by older implementations.</summary>
    Task<IReadOnlyList<ActionStatusCount>> CountByStatusAsync(ActionVisibilityScope scope, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This action repository cannot count actions by status.");

    /// <summary>The actions the scope sees that run on <paramref name="day"/> (same rule as projects), newest first, at most <paramref name="take"/> of them plus how many there are in all; filtered and projected by the database.</summary>
    Task<ActionsOnDay> ListRunningOnAsync(ActionVisibilityScope scope, DateOnly day, int take, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This action repository cannot list the actions of a day.");

    /// <summary>The actions the scope sees as list lines, newest first - projected and not tracked.</summary>
    Task<IReadOnlyList<ActionOverviewRow>> ListOverviewAsync(ActionVisibilityScope scope, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This action repository cannot list the portfolio overview.");

    /// <summary>The ids of the actions this user is responsible for that are new (open) or overdue (ended before <paramref name="today"/> and not completed).</summary>
    async Task<IReadOnlyList<Guid>> ListDueIdsForResponsibleAsync(Guid tenantId, Guid userId, DateOnly today, CancellationToken cancellationToken) =>
        (await ListAsync(tenantId, projectId: null, cancellationToken))
            .Where(action => action.ResponsibleUserId == userId && (action.Status == ActionStatus.Open || (action.EndDate < today && action.Status != ActionStatus.Completed)))
            .Select(action => action.Id).ToList();

    /// <summary>A default member, so another implementation (a test double, say) keeps compiling.</summary>
    Task RemoveAsync(ActionItem action, CancellationToken cancellationToken) => throw new NotSupportedException();
}
