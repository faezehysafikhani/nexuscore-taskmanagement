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

    Task AddAsync(Activity activity, CancellationToken cancellationToken);
    Task RemoveAsync(Activity activity, CancellationToken cancellationToken);
}
