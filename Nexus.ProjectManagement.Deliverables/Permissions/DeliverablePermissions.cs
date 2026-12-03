using NexusCore.Application.Identity.Permissions;

namespace Nexus.ProjectManagement.Deliverables.Permissions;

/// <summary>
/// Every permission here is decided in one project (<see cref="PermissionScope.Project"/>): <c>DeliverableService</c> asks the project's
/// roles before each operation. In a host that has not installed project roles the scope is not in force and these stay ordinary
/// organization-wide permissions.
/// </summary>
public static class DeliverablePermissions
{
    public const string View = "Deliverables.View";
    public const string Create = "Deliverables.Create";
    public const string Edit = "Deliverables.Edit";
    public const string Delete = "Deliverables.Delete";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(View, "Deliverables", "مشاهده تحویل‌دادنی‌ها", PermissionScope.Project),
        new(Create, "Deliverables", "ایجاد تحویل‌دادنی", PermissionScope.Project),
        new(Edit, "Deliverables", "ویرایش تحویل‌دادنی‌ها و وضعیت آن‌ها", PermissionScope.Project),
        // No route deletes a deliverable yet; declared per project so that the one that is added is decided like the others.
        new(Delete, "Deliverables", "حذف تحویل‌دادنی‌ها", PermissionScope.Project)
    ];
}

public sealed class DeliverablePermissionCatalog : IPermissionCatalog
{
    public IReadOnlyList<PermissionDefinition> GetPermissions() => DeliverablePermissions.All;
}
