using Nexus.ProjectManagement.Waterfall.Domain;

namespace Nexus.ProjectManagement.Waterfall.Application;

public interface IScheduleRevisionRepository
{
    Task<ScheduleRevision?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The project's revision still with the approvers (at most one), or null.</summary>
    Task<ScheduleRevision?> GetPendingAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>The newest revision of the project that was refused or could not be applied, or null (nothing newer was applied or is pending).</summary>
    Task<ScheduleRevision?> GetLastUnappliedAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>True when the project has a revision with its approvers; a single indexed lookup (the lock every change path asks).</summary>
    Task<bool> HasPendingAsync(Guid projectId, CancellationToken cancellationToken);

    Task AddAsync(ScheduleRevision revision, CancellationToken cancellationToken);
}
