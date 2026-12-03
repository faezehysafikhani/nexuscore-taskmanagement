using NexusCore.Application.Identity.Permissions;

namespace Nexus.ProjectManagement.Documents.Permissions;

/// <summary>
/// Every permission here is decided in one project (<see cref="PermissionScope.Project"/>): <c>ProjectDocumentService</c> (and the two
/// routes with no service of their own) ask the project's roles before each operation. In a host that has not installed project roles
/// the scope is not in force and these stay ordinary organization-wide permissions.
/// </summary>
public static class ProjectDocumentPermissions
{
    public const string View = "ProjectDocuments.View";
    public const string Upload = "ProjectDocuments.Upload";
    public const string Edit = "ProjectDocuments.Edit";
    public const string Delete = "ProjectDocuments.Delete";
    public const string Submit = "ProjectDocuments.Submit";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(View, "ProjectDocuments", "مشاهده و دریافت مستندات پروژه", PermissionScope.Project),
        new(Upload, "ProjectDocuments", "بارگذاری مستندات پروژه", PermissionScope.Project),
        new(Edit, "ProjectDocuments", "ویرایش مشخصات مستندات پروژه", PermissionScope.Project),
        new(Delete, "ProjectDocuments", "حذف مستندات پروژه", PermissionScope.Project),
        new(Submit, "ProjectDocuments", "ارسال مستندات پروژه برای تأیید", PermissionScope.Project)
    ];
}

public sealed class ProjectDocumentPermissionCatalog : IPermissionCatalog
{
    public IReadOnlyList<PermissionDefinition> GetPermissions() => ProjectDocumentPermissions.All;
}
