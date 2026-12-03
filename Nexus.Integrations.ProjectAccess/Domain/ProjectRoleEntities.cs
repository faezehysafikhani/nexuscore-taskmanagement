using NexusCore.SharedKernel.Domain;

namespace Nexus.Integrations.ProjectAccess.Domain;

/// <summary>
/// The roles a person can have in one project, whatever their place in the organization: the project's owner, its manager
/// and a member of its team. Stable keys the code relies on; their titles are only for display.
/// </summary>
public static class ProjectRoleKeys
{
    public const string Owner = "Owner";
    public const string Manager = "Manager";
    public const string Member = "Member";

    /// <summary>Not a role a person is given: whoever is responsible for an activity or task holds it in that one item (for the few
    /// permissions that apply to it, see <see cref="NexusCore.Application.Identity.Permissions.PermissionDefinition.AppliesToItemResponsible"/>).</summary>
    public const string Responsible = "Responsible";

    public static IReadOnlyList<string> All { get; } = [Owner, Manager, Member, Responsible];

    public static bool IsKnown(string key) => All.Contains(key, StringComparer.Ordinal);

    public static string TitleOf(string key) => key switch
    {
        Owner => "مالک پروژه",
        Manager => "مدیر پروژه",
        Member => "عضو تیم پروژه",
        Responsible => "مسئول فعالیت",
        _ => key
    };

    public static int OrderOf(string key) => key switch
    {
        Owner => 1,
        Manager => 2,
        Member => 3,
        Responsible => 4,
        _ => int.MaxValue
    };
}

/// <summary>
/// One tenant's project role and what it may do in a project by default (its template). The template is the full set
/// of project-scoped permissions the role holds, stored by permission name like a position's permissions.
/// </summary>
public sealed class ProjectRoleDefinition : AuditableEntity<Guid>
{
    private readonly List<ProjectRolePermission> _permissions = [];

    private ProjectRoleDefinition() : base(Guid.Empty)
    {
        Key = string.Empty;
        Title = string.Empty;
    }

    public ProjectRoleDefinition(Guid id, Guid tenantId, string key, string title, int sortOrder, IEnumerable<string> permissionNames) : base(id)
    {
        TenantId = tenantId;
        Key = key;
        Title = title;
        SortOrder = sortOrder;
        SetPermissions(permissionNames);
    }

    public Guid TenantId { get; private set; }
    public string Key { get; private set; }
    public string Title { get; private set; }
    public int SortOrder { get; private set; }
    public IReadOnlyCollection<ProjectRolePermission> Permissions => _permissions.AsReadOnly();

    /// <summary>Replaces the template by changing only the difference, so unchanged rows are neither deleted nor re-inserted.</summary>
    public void SetPermissions(IEnumerable<string> permissionNames)
    {
        var wanted = permissionNames.ToHashSet(StringComparer.Ordinal);
        _permissions.RemoveAll(permission => !wanted.Contains(permission.PermissionName));

        var held = _permissions.Select(permission => permission.PermissionName).ToHashSet(StringComparer.Ordinal);
        foreach (var name in wanted.Where(name => !held.Contains(name)))
        {
            _permissions.Add(new ProjectRolePermission(Id, name));
        }
    }
}

public sealed class ProjectRolePermission
{
    private ProjectRolePermission()
    {
        PermissionName = string.Empty;
    }

    public ProjectRolePermission(Guid roleId, string permissionName)
    {
        RoleId = roleId;
        PermissionName = permissionName;
    }

    public Guid RoleId { get; private set; }
    public string PermissionName { get; private set; }
}

/// <summary>
/// How one project differs from its role's template for one permission: granted (the template lacks it) or withheld (the
/// template has it). No row means the project follows the template. Rows exist only where they really differ.
/// <see cref="ProjectId"/> is a bare Guid, as every cross-module reference is.
/// </summary>
public sealed class ProjectRoleOverride : AuditableEntity<Guid>
{
    private ProjectRoleOverride() : base(Guid.Empty)
    {
        PermissionName = string.Empty;
    }

    public ProjectRoleOverride(Guid id, Guid tenantId, Guid projectId, Guid roleId, string permissionName, bool isGranted) : base(id)
    {
        TenantId = tenantId;
        ProjectId = projectId;
        RoleId = roleId;
        PermissionName = permissionName;
        IsGranted = isGranted;
    }

    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid RoleId { get; private set; }
    public string PermissionName { get; private set; }
    public bool IsGranted { get; private set; }

    public void SetGranted(bool isGranted) => IsGranted = isGranted;
}
