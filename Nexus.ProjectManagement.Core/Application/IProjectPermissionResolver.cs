namespace Nexus.ProjectManagement.Core.Application;

/// <summary>
/// Optional: whether the signed-in user holds a project-scoped permission (see <c>PermissionScope.Project</c>) in one
/// particular project, decided from the user's roles in that project and what the project grants those roles.
/// An integration that owns that decision registers it; with none registered there is no project-level rule and
/// <see cref="IProjectOwnershipAuthorizer.CheckPermissionAsync"/> allows, exactly as before the resolver existed.
/// The Core never depends on an implementation, so a host that does not install one is unaffected.
/// </summary>
public interface IProjectPermissionResolver
{
    /// <summary>Whether the signed-in user holds <paramref name="permission"/> in the project.</summary>
    Task<bool> HasAsync(Guid projectId, string permission, CancellationToken cancellationToken);

    /// <summary>Every project-scoped permission the signed-in user holds in the project (for the UI to show or hide actions).</summary>
    Task<IReadOnlySet<string>> ListAsync(Guid projectId, CancellationToken cancellationToken);
}
