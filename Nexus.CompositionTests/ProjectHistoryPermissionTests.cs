using Microsoft.EntityFrameworkCore;
using Nexus.ProjectManagement.History.Application;
using Nexus.ProjectManagement.History.Infrastructure;
using Nexus.ProjectManagement.History.Permissions;
using Nexus.ProjectManagement.Delegation.Permissions;
using NexusCore.Application.Identity.Permissions;

namespace Nexus.CompositionTests;

/// <summary>
/// A project's change history is read with a permission decided in that project. Delegation stays organization-wide on purpose: its
/// project is optional and its list is the caller's own.
/// </summary>
public sealed class ProjectHistoryPermissionTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private static (ProjectHistoryService Service, ProgrammableProjectRoles Roles) Build(bool withDecider = true)
    {
        var db = new ProjectHistoryDbContext(new DbContextOptionsBuilder<ProjectHistoryDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var roles = new ProgrammableProjectRoles();
        return (new ProjectHistoryService(new ProjectHistoryRepository(db), roles.Authorizer(withDecider)), roles);
    }

    private static ProjectHistoryQuery Query(Guid project) => new(Tenant, project, null, null, null, null, null, 0, 50);

    [Fact]
    public void TheHistoryPermissionIsDecidedPerProject_AndDelegationStaysOrganizationWide()
    {
        Assert.Equal(PermissionScope.Project, Assert.Single(ProjectHistoryPermissions.All).Scope);
        Assert.All(ItemDelegationPermissions.All, permission => Assert.Equal(PermissionScope.Global, permission.Scope));
    }

    [Fact]
    public async Task ReadingAProjectsHistory_NeedsItsViewPermission_InThatProject()
    {
        var (service, roles) = Build();
        var mine = Guid.NewGuid();
        var other = Guid.NewGuid();
        roles.Allow = (project, permission) => project == mine && permission == ProjectHistoryPermissions.View;

        Assert.True((await service.QueryAsync(Query(mine), default)).IsSuccess);
        Assert.Equal(ProgrammableProjectRoles.Denied, ResultErrors.Of(await service.QueryAsync(Query(other), default)));
    }

    [Fact]
    public async Task AMissingProject_IsStillAValidationError_BeforeAnyoneIsAsked()
    {
        var (service, roles) = Build();
        var asked = false;
        roles.Allow = (_, _) => asked = true;

        Assert.Equal("validation.error", ResultErrors.Of(await service.QueryAsync(Query(Guid.Empty), default))!.Code);
        Assert.False(asked);
    }

    [Fact]
    public async Task WithNoDeciderInstalled_NothingIsAsked()
    {
        var (service, _) = Build(withDecider: false);

        Assert.True((await service.QueryAsync(Query(Guid.NewGuid()), default)).IsSuccess);
    }
}
