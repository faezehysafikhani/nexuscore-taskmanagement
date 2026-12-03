using Nexus.Integrations.ProjectAccess.Domain;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Permissions;
using NexusCore.Application.Identity.Permissions;
using NexusCore.SharedKernel.Interfaces;

namespace Nexus.Integrations.ProjectAccess.Application;

/// <summary>
/// Decides a project-scoped permission for the signed-in user in one project.
///
/// <list type="bullet">
/// <item>A global permission is not decided here: it is the user's own grant, exactly as before.</item>
/// <item>Holding <c>Projects.ManageAll</c> (the administrator) holds every project-scoped permission.</item>
/// <item>Otherwise the user's roles in the project are found (owner and manager from the project, member from the team);
/// each role holds a permission when the project overrides it, or when its template has it if the project does not. The
/// user holds what any of their roles holds, plus what that needs (see <see cref="PermissionPrerequisites"/>).</item>
/// </list>
///
/// A project that does not exist, or that the user cannot see, is one they hold nothing in. With no signed-in user (a background
/// job) <see cref="HasAsync"/> answers yes, as <see cref="IScopedPermissionDecider"/> requires.
///
/// Never writes: a tenant that has not edited its template follows the built-in defaults. One instance serves one request,
/// so a project is worked out once per request however many checks it answers.
/// </summary>
public sealed class ProjectPermissionResolver(
    IProjectRepository projects,
    IProjectAccessRepository access,
    ProjectScopedPermissions scoped,
    PermissionScopeMap scopes,
    ICurrentUserContext currentUser,
    IProjectMembershipReader? membership = null) : IScopedPermissionDecider
{
    private readonly Dictionary<Guid, IReadOnlySet<string>> _held = [];

    public PermissionScope Scope => PermissionScope.Project;

    public async Task<bool> HasAsync(Guid projectId, string permission, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is null)
        {
            return true;
        }

        return scopes.Of(permission) == PermissionScope.Global
            ? currentUser.HasPermission(permission)
            : (await ListAsync(projectId, cancellationToken)).Contains(permission);
    }

    /// <summary>Every project-scoped permission the signed-in user holds in the project (for the UI to show or hide actions).</summary>
    public async Task<IReadOnlySet<string>> ListAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (!_held.TryGetValue(projectId, out var held))
        {
            held = await ResolveAsync(projectId, cancellationToken);
            _held[projectId] = held;
        }

        return held;
    }

    private async Task<IReadOnlySet<string>> ResolveAsync(Guid projectId, CancellationToken cancellationToken)
    {
        IReadOnlySet<string> none = new HashSet<string>(StringComparer.Ordinal);

        if (currentUser.UserId is not { } userId)
        {
            return none;
        }

        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        if (project is null || (currentUser.TenantId is { } tenant && tenant != project.TenantId))
        {
            return none;
        }

        if (currentUser.HasPermission(ProjectPermissions.ManageAll))
        {
            return scoped.Names;
        }

        var roleKeys = new List<string>();
        if (userId == project.OwnerUserId)
        {
            roleKeys.Add(ProjectRoleKeys.Owner);
        }

        if (userId == project.ManagerUserId)
        {
            roleKeys.Add(ProjectRoleKeys.Manager);
        }

        if (membership is not null && (await membership.ListProjectIdsForUserAsync(project.TenantId, userId, cancellationToken)).Contains(projectId))
        {
            roleKeys.Add(ProjectRoleKeys.Member);
        }

        if (roleKeys.Count == 0)
        {
            return none;
        }

        var storedRoles = await access.ListRolesAsync(project.TenantId, cancellationToken);
        var overrides = await access.ListOverridesAsync(projectId, cancellationToken);

        var granted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var roleKey in roleKeys)
        {
            var template = ProjectRoleTemplates.PermissionsOf(roleKey, storedRoles, scoped);
            var roleId = storedRoles.FirstOrDefault(role => role.Key == roleKey)?.Id;
            var differences = roleId is null
                ? new Dictionary<string, bool>(StringComparer.Ordinal)
                : overrides.Where(row => row.RoleId == roleId).ToDictionary(row => row.PermissionName, row => row.IsGranted, StringComparer.Ordinal);

            foreach (var name in scoped.Names)
            {
                if (differences.TryGetValue(name, out var overridden) ? overridden : template.Contains(name))
                {
                    granted.Add(name);
                }
            }
        }

        // What a held permission needs comes with it, as for every other grant; only per-project ones are answered here.
        return PermissionPrerequisites.Expand(granted).Where(scoped.Contains).ToHashSet(StringComparer.Ordinal);
    }
}
