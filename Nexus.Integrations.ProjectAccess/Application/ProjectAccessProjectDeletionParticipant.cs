using Nexus.ProjectManagement.Core.Application;

namespace Nexus.Integrations.ProjectAccess.Application;

/// <summary>A project's overrides never stop it being deleted; they mean nothing without it, so they go with it.</summary>
public sealed class ProjectAccessProjectDeletionParticipant(IProjectAccessRepository repository) : IProjectDeletionParticipant
{
    public Task<string?> GetBlockingReasonAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);

    public Task OnProjectDeletedAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        repository.DeleteProjectOverridesAsync(projectId, cancellationToken);
}
