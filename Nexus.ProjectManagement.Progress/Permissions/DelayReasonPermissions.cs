using NexusCore.Application.Identity.Permissions;

namespace Nexus.ProjectManagement.Progress.Permissions;

/// <summary>
/// Every permission here is decided in one project (<see cref="PermissionScope.Project"/>): <c>DelayReasonService</c> asks the project's
/// roles before each operation. In a host that has not installed project roles the scope is not in force and these stay ordinary
/// organization-wide permissions. (The progress-report permissions of the same module are not migrated yet.)
/// </summary>
public static class DelayReasonPermissions
{
    public const string View = "DelayReasons.View";
    public const string Create = "DelayReasons.Create";
    public const string Edit = "DelayReasons.Edit";
    public const string Delete = "DelayReasons.Delete";
    public const string Submit = "DelayReasons.Submit";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(View, "ProgressManagement", "مشاهده دلایل تأخیر پروژه", PermissionScope.Project),
        new(Create, "ProgressManagement", "ثبت دلیل تأخیر پروژه", PermissionScope.Project),
        new(Edit, "ProgressManagement", "ویرایش دلایل تأخیر پروژه", PermissionScope.Project),
        new(Delete, "ProgressManagement", "حذف دلایل تأخیر پروژه", PermissionScope.Project),
        new(Submit, "ProgressManagement", "ارسال دلایل تأخیر برای تأیید", PermissionScope.Project)
    ];
}

public sealed class DelayReasonPermissionCatalog : IPermissionCatalog
{
    public IReadOnlyList<PermissionDefinition> GetPermissions() => DelayReasonPermissions.All;
}
