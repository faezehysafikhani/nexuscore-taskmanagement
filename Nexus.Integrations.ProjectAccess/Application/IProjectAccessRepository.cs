using Nexus.Integrations.ProjectAccess.Domain;
using NexusCore.SharedKernel.Interfaces;

namespace Nexus.Integrations.ProjectAccess.Application;

/// <summary>Distinct type identity so DI does not collide with other modules' IUnitOfWork registrations.</summary>
public interface IProjectAccessUnitOfWork : IUnitOfWork;

public interface IProjectAccessRepository
{
    /// <summary>The tenant's stored roles with their templates; empty until its template is first edited.</summary>
    Task<IReadOnlyList<ProjectRoleDefinition>> ListRolesAsync(Guid tenantId, CancellationToken cancellationToken);

    Task AddRolesAsync(IEnumerable<ProjectRoleDefinition> roles, CancellationToken cancellationToken);

    Task<IReadOnlyList<ProjectRoleOverride>> ListOverridesAsync(Guid projectId, CancellationToken cancellationToken);

    Task AddOverridesAsync(IEnumerable<ProjectRoleOverride> overrides, CancellationToken cancellationToken);

    void RemoveOverrides(IEnumerable<ProjectRoleOverride> overrides);

    /// <summary>Removes every override of the project, saving immediately (it is bookkeeping that means nothing without the project).</summary>
    Task DeleteProjectOverridesAsync(Guid projectId, CancellationToken cancellationToken);
}
