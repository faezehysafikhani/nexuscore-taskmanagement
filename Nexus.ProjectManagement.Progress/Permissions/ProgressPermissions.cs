using NexusCore.Application.Identity.Permissions;

namespace Nexus.ProjectManagement.Progress.Permissions;

/// <summary>
/// Every permission here is decided in one project (<see cref="PermissionScope.Project"/>): <c>ProgressService</c> (and the executive
/// summary route, which has no service of its own) ask the project's roles before each operation. In a host that has not installed
/// project roles the scope is not in force and these stay ordinary organization-wide permissions.
/// </summary>
public static class ProgressPermissions
{
    public const string View = "ProjectProgress.View";
    public const string Create = "ProjectProgress.Create";
    public const string Edit = "ProjectProgress.Edit";
    public const string Delete = "ProjectProgress.Delete";
    public const string Submit = "ProjectProgress.Submit";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(View, "ProgressManagement", "مشاهده گزارش‌های وضعیت پروژه", PermissionScope.Project),
        new(Create, "ProgressManagement", "ایجاد گزارش وضعیت پروژه", PermissionScope.Project),
        new(Edit, "ProgressManagement", "ویرایش گزارش‌های وضعیت پروژه", PermissionScope.Project),
        new(Delete, "ProgressManagement", "حذف گزارش‌های وضعیت پروژه", PermissionScope.Project),
        new(Submit, "ProgressManagement", "ارسال گزارش‌های وضعیت برای تأیید", PermissionScope.Project)
    ];
}

public sealed class ProgressPermissionCatalog : IPermissionCatalog
{
    public IReadOnlyList<PermissionDefinition> GetPermissions() => ProgressPermissions.All;
}
