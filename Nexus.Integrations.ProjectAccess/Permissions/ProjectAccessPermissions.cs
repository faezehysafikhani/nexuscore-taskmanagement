using NexusCore.Application.Identity.Permissions;

namespace Nexus.Integrations.ProjectAccess.Permissions;

public static class ProjectAccessPermissions
{
    /// <summary>Organization-wide: change what each project role may do by default.</summary>
    public const string ManageTemplates = "ProjectAccess.ManageTemplates";

    /// <summary>In one project: change what its roles may do there, differently from the default.</summary>
    public const string ManageProject = "ProjectAccess.ManageProject";

    /// <summary>In one project: see what its roles may do there.</summary>
    public const string View = "ProjectAccess.View";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(ManageTemplates, "ProjectAccess", "مدیریت دسترسی پیش‌فرض نقش‌های پروژه"),
        new(ManageProject, "ProjectAccess", "تعیین دسترسی نقش‌ها در همین پروژه", PermissionScope.Project),
        new(View, "ProjectAccess", "مشاهده دسترسی نقش‌ها در همین پروژه", PermissionScope.Project)
    ];
}

public sealed class ProjectAccessPermissionCatalog : IPermissionCatalog
{
    public IReadOnlyList<PermissionDefinition> GetPermissions() => ProjectAccessPermissions.All;
}
