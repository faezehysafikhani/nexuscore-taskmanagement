using Nexus.Integrations.ProjectAccess.Domain;
using NexusCore.Application.Identity.Permissions;

namespace Nexus.Integrations.ProjectAccess.Application;

/// <summary>
/// The permissions decided per project: every <see cref="PermissionScope.Project"/> definition the installed modules declare,
/// and what each project role holds by default until a tenant edits its template.
/// </summary>
public sealed class ProjectScopedPermissions
{
    private readonly IReadOnlyList<PermissionDefinition> _all;
    private readonly HashSet<string> _names;
    private readonly HashSet<string> _forResponsible;

    public ProjectScopedPermissions(IEnumerable<IPermissionCatalog> catalogs)
    {
        _all = catalogs
            .SelectMany(catalog => catalog.GetPermissions())
            .Where(definition => definition.Scope == PermissionScope.Project)
            .DistinctBy(definition => definition.Name, StringComparer.Ordinal)
            .OrderBy(definition => definition.Module, StringComparer.Ordinal)
            .ThenBy(definition => definition.Name, StringComparer.Ordinal)
            .ToList();
        _names = _all.Select(definition => definition.Name).ToHashSet(StringComparer.Ordinal);
        _forResponsible = _all.Where(definition => definition.AppliesToItemResponsible).Select(definition => definition.Name).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The permissions the item's responsible person can hold there (the only ones the "responsible" role has cells for).</summary>
    public IReadOnlySet<string> ForResponsible => _forResponsible;

    /// <summary>The permissions a role has a cell for: every per-project permission, except that the responsible role has only its own few.</summary>
    public IReadOnlySet<string> NamesFor(string roleKey) => roleKey == ProjectRoleKeys.Responsible ? _forResponsible : _names;

    public IReadOnlyList<PermissionDefinition> All => _all;

    public IReadOnlySet<string> Names => _names;

    public bool Contains(string permissionName) => _names.Contains(permissionName);

    /// <summary>
    /// What a role holds when its tenant has not edited its template. The owner and the manager hold every project-scoped
    /// permission; a team member may only look (the permissions named <c>*.View</c>). This only seeds a tenant's template,
    /// which the tenant then edits, so it is one place to change if the starting point should differ.
    /// </summary>
    public IReadOnlySet<string> DefaultsFor(string roleKey) => roleKey switch
    {
        ProjectRoleKeys.Owner or ProjectRoleKeys.Manager => _names,
        ProjectRoleKeys.Member => _names.Where(name => name.EndsWith(".View", StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.Ordinal),
        // Whoever is responsible for an activity reports its progress and sends its status; nothing else of the activity is theirs.
        ProjectRoleKeys.Responsible => _forResponsible,
        _ => new HashSet<string>(StringComparer.Ordinal)
    };
}

/// <summary>Which template applies to a role: the tenant's own once it has one, the defaults until then.</summary>
public static class ProjectRoleTemplates
{
    /// <summary>
    /// The project-scoped permissions the role holds by default. A tenant with no stored roles follows
    /// <see cref="ProjectScopedPermissions.DefaultsFor"/>; once it has them, its stored template is the whole truth (limited to
    /// permissions still declared, so one a module no longer declares grants nothing).
    /// </summary>
    public static IReadOnlySet<string> PermissionsOf(string roleKey, IReadOnlyList<ProjectRoleDefinition> storedRoles, ProjectScopedPermissions scoped)
    {
        var stored = storedRoles.FirstOrDefault(role => role.Key == roleKey);
        return stored is null
            ? scoped.DefaultsFor(roleKey)
            : stored.Permissions.Select(permission => permission.PermissionName).Where(scoped.NamesFor(roleKey).Contains).ToHashSet(StringComparer.Ordinal);
    }
}
