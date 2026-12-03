using NexusCore.Application.Identity.Permissions;

namespace Nexus.ProjectManagement.Contracts.Permissions;

public static class ContractPermissions
{
    public const string View = "Contracts.View";
    public const string Create = "Contracts.Create";
    public const string Edit = "Contracts.Edit";
    public const string Delete = "Contracts.Delete";
    public const string Submit = "Contracts.Submit";
    public const string ManageAddenda = "Contracts.ManageAddenda";
    public const string ManageInvoices = "Contracts.ManageInvoices";
    public const string RecordPayments = "Contracts.RecordPayments";

    /// <summary>Seeing a project's invoices, apart from its contracts (the old access matrix kept the two apart, and so do project roles).
    /// Named "*.View" so the default Team Member template, which gets every view, includes it as the matrix's default did.
    /// Only decided where project roles are on; elsewhere invoices follow <see cref="View"/> as before.</summary>
    public const string ViewInvoices = "ContractInvoices.View";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(View, "ContractManagement", "مشاهده قراردادها، الحاقیه‌ها و صورتحساب‌ها (با نقش‌های پروژه: بدون صورتحساب‌ها)", PermissionScope.Project),
        new(Create, "ContractManagement", "ثبت قرارداد", PermissionScope.Project),
        new(Edit, "ContractManagement", "ویرایش قرارداد و تغییر وضعیت آن", PermissionScope.Project),
        new(Delete, "ContractManagement", "حذف قرارداد", PermissionScope.Project),
        new(Submit, "ContractManagement", "ارسال قرارداد، الحاقیه و صورتحساب برای تأیید", PermissionScope.Project),
        new(ManageAddenda, "ContractManagement", "مدیریت الحاقیه‌های قرارداد", PermissionScope.Project),
        new(ManageInvoices, "ContractManagement", "مدیریت صورتحساب‌های قرارداد", PermissionScope.Project),
        new(RecordPayments, "ContractManagement", "ثبت پرداخت صورتحساب", PermissionScope.Project),
        new(ViewInvoices, "ContractManagement", "مشاهده صورتحساب‌ها و پرداخت‌ها (فقط با نقش‌های پروژه)", PermissionScope.Project)
    ];
}

public sealed class ContractPermissionCatalog : IPermissionCatalog
{
    public IReadOnlyList<PermissionDefinition> GetPermissions() => ContractPermissions.All;
}
