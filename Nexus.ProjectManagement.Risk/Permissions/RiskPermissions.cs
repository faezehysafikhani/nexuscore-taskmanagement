using NexusCore.Application.Identity.Permissions;

namespace Nexus.ProjectManagement.RiskManagement.Permissions;

/// <summary>
/// Every permission here is decided in one project (<see cref="PermissionScope.Project"/>): <c>RiskService</c> and
/// <c>RiskResponseSubmissionService</c> ask the project's roles before each operation. In a host that has not installed project
/// roles the scope is not in force and these stay ordinary organization-wide permissions.
/// </summary>
public static class RiskPermissions
{
    public const string View = "Risks.View";
    public const string Create = "Risks.Create";
    public const string Edit = "Risks.Edit";
    public const string Delete = "Risks.Delete";
    public const string Submit = "Risks.Submit";
    public const string SubmitResponse = "RiskResponse.Submit";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(View, "RiskManagement", "مشاهده فهرست ریسک‌ها", PermissionScope.Project),
        new(Create, "RiskManagement", "ایجاد ریسک", PermissionScope.Project),
        new(Edit, "RiskManagement", "ویرایش ریسک‌ها", PermissionScope.Project),
        new(Delete, "RiskManagement", "حذف ریسک‌ها", PermissionScope.Project),
        new(Submit, "RiskManagement", "ارسال ریسک‌ها برای تأیید", PermissionScope.Project),
        new(SubmitResponse, "RiskManagement", "ارسال گزارش وضعیت اقدام پاسخ ریسک برای صحه‌گذاری", PermissionScope.Project)
    ];
}

public sealed class RiskPermissionCatalog : IPermissionCatalog
{
    public IReadOnlyList<PermissionDefinition> GetPermissions() => RiskPermissions.All;
}
