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

    /// <summary>
    /// The same for one item (an activity, a task). Besides what the person's roles in the project give, whoever is responsible for
    /// the item holds, in that item, what the project's "responsible" role holds (only permissions that apply to it).
    /// </summary>
    public async Task<bool> HasAsync(Guid projectId, string permission, ScopedItem item, CancellationToken cancellationToken)
    {
        if (await HasAsync(projectId, permission, cancellationToken))
        {
            return true;
        }

        return currentUser.UserId is { } userId && item.ResponsibleUserId == userId && scoped.ForResponsible.Contains(permission)
            && (await ListResponsibleAsync(projectId, cancellationToken)).Contains(permission)
            && await IsOnProjectAsync(projectId, userId, cancellationToken);
    }

    /// <summary>Being named responsible only counts for someone on the project (owner, manager, team member); anyone else named by mistake gets nothing.</summary>
    private async Task<bool> IsOnProjectAsync(Guid projectId, Guid userId, CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        if (project is null)
        {
            return false;
        }

        return userId == project.OwnerUserId || userId == project.ManagerUserId
            || (membership is not null && (await membership.ListProjectIdsForUserAsync(project.TenantId, userId, cancellationToken)).Contains(projectId));
    }

    private readonly Dictionary<Guid, IReadOnlySet<string>> _heldAsResponsible = [];

    private async Task<IReadOnlySet<string>> ListResponsibleAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (_heldAsResponsible.TryGetValue(projectId, out var held))
        {
            return held;
        }

        held = new HashSet<string>(StringComparer.Ordinal);
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        if (project is not null && (currentUser.TenantId is not { } tenant || tenant == project.TenantId))
        {
            var granted = GrantedBy(
                ProjectRoleKeys.Responsible,
                await access.ListRolesAsync(project.TenantId, cancellationToken),
                await access.ListOverridesAsync(projectId, cancellationToken));
            // What a held permission needs comes with it, but only what the responsible role itself has cells for (so no project-wide view).
            held = PermissionPrerequisites.Expand(granted).Where(scoped.ForResponsible.Contains).ToHashSet(StringComparer.Ordinal);
        }

        _heldAsResponsible[projectId] = held;
        return held;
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
            granted.UnionWith(GrantedBy(roleKey, storedRoles, overrides));
        }

        // What a held permission needs comes with it, as for every other grant; only per-project ones are answered here.
        return PermissionPrerequisites.Expand(granted).Where(scoped.Contains).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>What one role holds in the project: its cells where the project overrides them, the tenant's template elsewhere.</summary>
    private HashSet<string> GrantedBy(string roleKey, IReadOnlyList<ProjectRoleDefinition> storedRoles, IReadOnlyList<ProjectRoleOverride> overrides)
    {
        var template = ProjectRoleTemplates.PermissionsOf(roleKey, storedRoles, scoped);
        var roleId = storedRoles.FirstOrDefault(role => role.Key == roleKey)?.Id;
        var differences = roleId is null
            ? new Dictionary<string, bool>(StringComparer.Ordinal)
            : overrides.Where(row => row.RoleId == roleId).ToDictionary(row => row.PermissionName, row => row.IsGranted, StringComparer.Ordinal);

        var granted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in scoped.NamesFor(roleKey))
        {
            if (differences.TryGetValue(name, out var overridden) ? overridden : template.Contains(name))
            {
                granted.Add(name);
            }
        }

        return granted;
    }
}
