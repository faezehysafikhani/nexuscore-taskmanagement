using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Application.Dtos;
using Nexus.ProjectManagement.Core.Domain;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

/// <summary>
/// The project roles a module's service tests run against: one signed-in user, the projects that exist, and a programmable answer to
/// "does the user hold this permission in this project". Shared by every module migrated to per-project permissions.
/// </summary>
internal sealed class ProgrammableProjectRoles(Guid tenant, params Project[] projects)
{
    public Guid Tenant { get; } = tenant;

    public Guid User { get; } = Guid.NewGuid();

    /// <summary>(project, permission) -> held. Nothing, until a test says otherwise.</summary>
    public Func<Guid, string, bool> Allow { get; set; } = (_, _) => false;

    /// <summary>The real authorizer, asking <see cref="Allow"/> - or, without a resolver, a host with no project roles installed.</summary>
    public ProjectOwnershipAuthorizer Authorizer(bool withResolver = true) =>
        new(new Projects(projects), new SignedIn(User, Tenant), new ProjectOptions(), permissionResolver: withResolver ? new Resolver(this) : null);

    private sealed class SignedIn(Guid user, Guid tenant) : ICurrentUserContext
    {
        public Guid? UserId => user;
        public Guid? TenantId => tenant;
        public string? Email => null;
        public string? IpAddress => null;
    }

    private sealed class Resolver(ProgrammableProjectRoles roles) : IProjectPermissionResolver
    {
        public Task<bool> HasAsync(Guid projectId, string permission, CancellationToken ct) => Task.FromResult(roles.Allow(projectId, permission));

        /// <summary>Module services only ask <see cref="HasAsync"/>; a test that needs the list uses the real resolver.</summary>
        public Task<IReadOnlySet<string>> ListAsync(Guid projectId, CancellationToken ct) =>
            throw new NotSupportedException("Module services ask HasAsync; use the real resolver to test ListAsync.");
    }

    private sealed class Projects(Project[] all) : IProjectRepository
    {
        public Task<Project?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(all.SingleOrDefault(p => p.Id == id));
        public Task<PagedResult<Project>> ListAsync(ListProjectsRequest request, CancellationToken ct) =>
            Task.FromResult(new PagedResult<Project>(all, request.PageNumber, request.PageSize, all.Length));
        public Task<bool> CodeExistsAsync(Guid tenantId, string code, Guid? excludeId, CancellationToken ct) => Task.FromResult(false);
        public Task AddAsync(Project project, CancellationToken ct) => Task.CompletedTask;
        public Task RemoveAsync(Project project, CancellationToken ct) => Task.CompletedTask;
    }
}

internal static class ResultErrors
{
    public static Error? Of<T>(Result<T> result) => result.IsFailure ? result.Error : null;

    public static Error? Of(Result result) => result.IsFailure ? result.Error : null;
}
