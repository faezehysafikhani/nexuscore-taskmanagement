using NexusCore.Application.Identity.Permissions;

namespace Nexus.ProjectManagement.StakeholderManagement.Permissions;

/// <summary>
/// Every permission here is decided in one project (<see cref="PermissionScope.Project"/>): <c>StakeholderService</c> asks the
/// project's roles before each operation. In a host that has not installed project roles the scope is not in force and these stay
/// ordinary organization-wide permissions.
/// </summary>
public static class StakeholderPermissions
{
    public const string View = "Stakeholders.View";
    public const string Create = "Stakeholders.Create";
    public const string Edit = "Stakeholders.Edit";
    public const string Delete = "Stakeholders.Delete";
    public const string Submit = "Stakeholders.Submit";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(View, "StakeholderManagement", "مشاهده فهرست ذی‌نفعان", PermissionScope.Project),
        new(Create, "StakeholderManagement", "ایجاد ذی‌نفع", PermissionScope.Project),
        new(Edit, "StakeholderManagement", "ویرایش ذی‌نفعان", PermissionScope.Project),
        new(Delete, "StakeholderManagement", "حذف ذی‌نفعان", PermissionScope.Project),
        new(Submit, "StakeholderManagement", "ارسال ذی‌نفعان برای تأیید", PermissionScope.Project)
    ];
}

public sealed class StakeholderPermissionCatalog : IPermissionCatalog
{
    public IReadOnlyList<PermissionDefinition> GetPermissions() => StakeholderPermissions.All;
}
