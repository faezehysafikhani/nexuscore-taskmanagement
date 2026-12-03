using NexusCore.Application.Identity.Permissions;

namespace Nexus.ProjectManagement.Team.Permissions;

/// <summary>
/// Every permission here is decided in one project (<see cref="PermissionScope.Project"/>): <c>TeamService</c> asks the project's roles
/// before each operation. The team is what makes someone the project's member, so whoever holds <see cref="ManageMembers"/> decides who
/// gets the member role. In a host that has not installed project roles these stay ordinary organization-wide permissions.
/// </summary>
public static class TeamPermissions
{
    public const string View = "ProjectTeam.View";
    public const string ManageMembers = "ProjectTeam.ManageMembers";
    public const string ManageGovernance = "ProjectTeam.ManageGovernance";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(View, "ProjectTeam", "مشاهده اعضای تیم پروژه و نقش‌های راهبری", PermissionScope.Project),
        new(ManageMembers, "ProjectTeam", "افزودن یا حذف اعضای تیم پروژه", PermissionScope.Project),
        new(ManageGovernance, "ProjectTeam", "مدیریت نقش‌های راهبری پروژه", PermissionScope.Project)
    ];
}

public sealed class TeamPermissionCatalog : IPermissionCatalog
{
    public IReadOnlyList<PermissionDefinition> GetPermissions() => TeamPermissions.All;
}
