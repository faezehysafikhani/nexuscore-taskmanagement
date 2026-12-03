using NexusCore.Application.Identity.Permissions;

namespace Nexus.ProjectManagement.Kpi.Permissions;

/// <summary>
/// Every permission here is decided in one project (<see cref="PermissionScope.Project"/>): <c>KpiService</c> asks the project's
/// roles before each operation. In a host that has not installed project roles the scope is not in force and these stay ordinary
/// organization-wide permissions.
/// </summary>
public static class KpiPermissions
{
    public const string View = "Kpi.View";
    public const string Create = "Kpi.Create";
    public const string Edit = "Kpi.Edit";
    public const string Delete = "Kpi.Delete";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(View, "Kpi", "مشاهده شاخص‌های کلیدی عملکرد", PermissionScope.Project),
        new(Create, "Kpi", "ایجاد شاخص کلیدی عملکرد", PermissionScope.Project),
        new(Edit, "Kpi", "ویرایش شاخص‌های کلیدی عملکرد", PermissionScope.Project),
        new(Delete, "Kpi", "حذف شاخص‌های کلیدی عملکرد", PermissionScope.Project)
    ];
}

public sealed class KpiPermissionCatalog : IPermissionCatalog
{
    public IReadOnlyList<PermissionDefinition> GetPermissions() => KpiPermissions.All;
}
