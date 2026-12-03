using NexusCore.Application.Identity.Permissions;

namespace Nexus.ProjectManagement.Agile.Permissions;

/// <summary>
/// Every permission here is decided in one project (<see cref="PermissionScope.Project"/>): the Agile services ask the project's roles
/// before each operation. In a host that has not installed project roles the scope is not in force and these stay ordinary
/// organization-wide permissions.
/// </summary>
public static class AgilePermissions
{
    public const string View = "AgileTasks.View";
    public const string Create = "AgileTasks.Create";
    public const string Edit = "AgileTasks.Edit";
    public const string Delete = "AgileTasks.Delete";
    public const string Submit = "AgileTasks.Submit";

    /// <summary>Asking for a task to move to another column and have it confirmed (decided by the approval workflow).</summary>
    public const string SubmitStatus = "AgileStatus.Submit";

    /// <summary>Create, edit, start, complete and delete sprints and put tasks into them.</summary>
    public const string ManageSprints = "AgileSprints.Manage";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(View, "AgilePlanning", "مشاهده بورد وظایف چابک", PermissionScope.Project),
        new(Create, "AgilePlanning", "ایجاد وظیفه چابک", PermissionScope.Project),
        new(Edit, "AgilePlanning", "ویرایش وظایف چابک", PermissionScope.Project),
        new(Delete, "AgilePlanning", "حذف وظایف چابک", PermissionScope.Project),
        new(Submit, "AgilePlanning", "ارسال وظایف چابک برای تأیید", PermissionScope.Project),
        new(SubmitStatus, "AgilePlanning", "ارسال درخواست تغییر وضعیت وظیفه چابک برای تأیید", PermissionScope.Project, AppliesToItemResponsible: true),
        new(ManageSprints, "AgilePlanning", "مدیریت اسپرینت‌ها: ایجاد، شروع، پایان و تخصیص وظایف", PermissionScope.Project)
    ];
}

public sealed class AgilePermissionCatalog : IPermissionCatalog
{
    public IReadOnlyList<PermissionDefinition> GetPermissions() => AgilePermissions.All;
}
