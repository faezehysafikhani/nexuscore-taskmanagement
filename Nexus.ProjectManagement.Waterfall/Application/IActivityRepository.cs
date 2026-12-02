using Nexus.ProjectManagement.Waterfall.Domain;

namespace Nexus.ProjectManagement.Waterfall.Application;

public interface IActivityRepository
{
    Task<Activity?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The full WBS tree for a project (flat list; hierarchy is reconstructed from ParentActivityId).</summary>
    Task<IReadOnlyList<Activity>> ListByProjectAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>The activities a user is responsible for that have no sub-activities (the ones work is reported on), across projects.
    /// A repository written before this existed reports it as unsupported.</summary>
    Task<IReadOnlyList<Activity>> ListAssignedLeavesAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This activity repository cannot list a user's activities.");

    /// <summary>
    /// Only the (id, project) of the user's activities without sub-activities that are new (no progress yet) or overdue (past their end,
    /// not finished) - chosen by the database, nothing tracked. The default asks <see cref="ListAssignedLeavesAsync"/> and filters here.
    /// </summary>
    async Task<IReadOnlyList<(Guid Id, Guid ProjectId)>> ListDueLeavesAsync(Guid tenantId, Guid userId, DateOnly today, CancellationToken cancellationToken) =>
        (await ListAssignedLeavesAsync(tenantId, userId, cancellationToken))
            .Where(activity => activity.ActualProgress == 0 || (activity.EndDate < today && activity.ActualProgress < 100))
            .Select(activity => (activity.Id, activity.ProjectId)).ToList();

    Task AddAsync(Activity activity, CancellationToken cancellationToken);
    Task RemoveAsync(Activity activity, CancellationToken cancellationToken);
}
