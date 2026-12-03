using NexusCore.Application.Identity.Permissions;

namespace Nexus.ProjectManagement.History.Permissions;

/// <summary>Decided in one project (<see cref="PermissionScope.Project"/>): <c>ProjectHistoryService</c> asks the project's roles. In a host
/// that has not installed project roles the scope is not in force and this stays an ordinary organization-wide permission.</summary>
public static class ProjectHistoryPermissions
{
    public const string View = "ProjectHistory.View";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(View, "ProjectHistory", "مشاهده تاریخچه تغییرات پروژه", PermissionScope.Project)
    ];
}

public sealed class ProjectHistoryPermissionCatalog : IPermissionCatalog
{
    public IReadOnlyList<PermissionDefinition> GetPermissions() => ProjectHistoryPermissions.All;
}
