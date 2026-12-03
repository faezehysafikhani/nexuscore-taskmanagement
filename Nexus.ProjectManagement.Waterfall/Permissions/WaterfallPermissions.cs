using NexusCore.Application.Identity.Permissions;

namespace Nexus.ProjectManagement.Waterfall.Permissions;

/// <summary>
/// Decided in one project (<see cref="PermissionScope.Project"/>), except <see cref="ConfirmProgress"/>: the services ask the project's roles
/// before each operation, and the schedule routes ask in their endpoints (the schedule service is also a calculation other modules use,
/// such as the portfolio's progress, so it does not ask itself). In a host that has not installed project roles the scope is not in force
/// and these stay ordinary organization-wide permissions.
/// </summary>
public static class WaterfallPermissions
{
    public const string View = "WaterfallActivities.View";
    public const string Create = "WaterfallActivities.Create";
    public const string Edit = "WaterfallActivities.Edit";
    public const string Delete = "WaterfallActivities.Delete";
    public const string Submit = "WaterfallActivities.Submit";

    /// <summary>Reporting an activity's progress for confirmation (the report is decided by the approval workflow).</summary>
    public const string SubmitProgress = "WaterfallProgress.Submit";

    /// <summary>Dependencies, schedule calculation and its application, baselines, progress
    /// snapshots and MS Project import: everything that shapes the plan rather than one activity.</summary>
    public const string ManageSchedule = "WaterfallSchedule.Manage";

    /// <summary>
    /// Organization-wide: setting the confirmed progress of a report while deciding it, for approvers who have no role in the project.
    /// Someone who may edit the project's activities (<see cref="Edit"/> in the project) may do it too. Takes effect with project roles;
    /// without them the route keeps asking for <see cref="Edit"/>, as before.
    /// </summary>
    public const string ConfirmProgress = "WaterfallProgress.Confirm";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(View, "WaterfallPlanning", "مشاهده فعالیت‌های ساختار شکست کار", PermissionScope.Project),
        new(Create, "WaterfallPlanning", "ایجاد فعالیت ساختار شکست کار", PermissionScope.Project),
        new(Edit, "WaterfallPlanning", "ویرایش فعالیت‌ها و پیشرفت ساختار شکست کار", PermissionScope.Project),
        new(Delete, "WaterfallPlanning", "حذف فعالیت‌های ساختار شکست کار", PermissionScope.Project),
        new(Submit, "WaterfallPlanning", "ارسال فعالیت‌ها برای تأیید", PermissionScope.Project),
        new(SubmitProgress, "WaterfallPlanning", "ثبت گزارش پیشرفت فعالیت برای تأیید", PermissionScope.Project, AppliesToItemResponsible: true),
        new(ManageSchedule, "WaterfallPlanning", "مدیریت زمان‌بندی: وابستگی‌ها، محاسبه برنامه، خط مبنا و اسنپ‌شات پیشرفت", PermissionScope.Project),
        new(ConfirmProgress, "WaterfallPlanning", "ثبت درصد پیشرفت تأییدی هنگام رد گزارش پیشرفت (برای تأییدکنندگان)")
    ];
}

public sealed class WaterfallPermissionCatalog : IPermissionCatalog
{
    public IReadOnlyList<PermissionDefinition> GetPermissions() => WaterfallPermissions.All;
}
