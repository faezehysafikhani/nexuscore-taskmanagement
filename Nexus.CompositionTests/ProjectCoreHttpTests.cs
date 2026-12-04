using System.Net;
using Nexus.ProjectManagement.Core.Permissions;
using NexusCore.Application.Identity.Permissions;

namespace Nexus.CompositionTests;

/// <summary>
/// Editing, sending for approval and archiving a project, over HTTP with project roles on: each is decided by the person's role in
/// that project. Creating, viewing and permanent removal stay organization-wide.
/// </summary>
public sealed class ProjectCoreHttpTests(ProjectRolesEnabledHost host) : IClassFixture<ProjectRolesEnabledHost>
{
    private const string Base = "/api/project-management/projects";

    /// <summary>Every route the project endpoints map, relative to its base (the safety net compares it with what is mapped).</summary>
    public static readonly string[] KnownRoutes =
    [
        "GET /", "POST /progress", "GET /calendar-usage", "GET /{id:guid}", "POST /check", "POST /", "PUT /{id:guid}",
        "POST /{id:guid}/archive", "PUT /{id:guid}/status", "DELETE /{id:guid}", "POST /{id:guid}/submit-for-approval", "POST /{id:guid}/approval/sync",
    ];

    private sealed record Ids(Guid Project, Guid Manager, Guid Owner);

    private static readonly ProjectRoute<Ids>[] Routes =
    [
        new(ProjectPermissions.Edit, HttpMethod.Put, i => $"{Base}/{i.Project}", i => new { name = "Renamed", code = "RN-1", managerUserId = i.Manager, ownerUserId = i.Owner }),
        new(ProjectPermissions.Edit, HttpMethod.Put, i => $"{Base}/{i.Project}/status", _ => new { status = "Active" }),
        new(ProjectPermissions.Submit, HttpMethod.Post, i => $"{Base}/{i.Project}/submit-for-approval", _ => null),
        new(ProjectPermissions.Delete, HttpMethod.Post, i => $"{Base}/{i.Project}/archive", _ => null),
    ];

    private async Task<(Ids Ids, ProjectRolesScene Scene)> SeedAsync(Guid? tenant = null)
    {
        var scene = await ProjectRolesScene.CreateAsync(host, tenant);
        return (new Ids(scene.ProjectId, scene.Manager.Id, scene.Owner.Id), scene);
    }

    private Task AssertRoutesAsync(PmCaller caller, Ids ids, Func<ProjectRoute<Ids>, bool> allowed, string who) =>
        ProjectRouteTable.AssertAsync(host, caller, ids, Routes, allowed, who);

    [Fact]
    public void EditSubmitAndArchive_AreDecidedPerProject_TheRestAreNot()
    {
        var scopes = ProjectPermissions.All.ToDictionary(p => p.Name, p => p.Scope);

        Assert.Equal(PermissionScope.Project, scopes[ProjectPermissions.Edit]);
        Assert.Equal(PermissionScope.Project, scopes[ProjectPermissions.Submit]);
        Assert.Equal(PermissionScope.Project, scopes[ProjectPermissions.Delete]);
        Assert.Equal(PermissionScope.Global, scopes[ProjectPermissions.View]);
        Assert.Equal(PermissionScope.Global, scopes[ProjectPermissions.Create]);
        Assert.Equal(PermissionScope.Global, scopes[ProjectPermissions.Remove]);
        Assert.Equal(PermissionScope.Global, scopes[ProjectPermissions.ManageAll]);
    }

    [Fact]
    public async Task TheManager_MayUseEveryRoute_WithNoOrganizationWidePermission()
    {
        var (ids, scene) = await SeedAsync();

        await AssertRoutesAsync(scene.Manager, ids, _ => true, "manager");
    }

    [Fact]
    public async Task ATeamMember_MayNotChangeTheProject_ByDefault()
    {
        var (ids, scene) = await SeedAsync();

        await AssertRoutesAsync(scene.Member, ids, _ => false, "member");
    }

    [Fact]
    public async Task APersonWithNoRole_AndSomeoneHoldingTheGlobalGrantsOnly_AreRefused_ButTheAdministratorIsNot()
    {
        var (ids, scene) = await SeedAsync();
        var claimOnly = await host.UserAsync(null, ProjectPermissions.Edit, ProjectPermissions.Submit, ProjectPermissions.Delete);
        var admin = await host.UserAsync(host.Tenant, ProjectPermissions.ManageAll);

        await AssertRoutesAsync(scene.Outsider, ids, _ => false, "outsider");
        await AssertRoutesAsync(claimOnly, ids, _ => false, "organization-wide grant");
        await AssertRoutesAsync(admin, ids, _ => true, "administrator");
    }

    [Fact]
    public async Task EachRoute_NeedsExactlyItsOwnPermission()
    {
        foreach (var held in Routes.Select(r => r.Permission).Distinct())
        {
            var tenant = await host.NewTenantAsync();
            var (ids, scene) = await SeedAsync(tenant);
            await ProjectRouteTable.MemberHoldsOnlyAsync(host, tenant, held);

            await AssertRoutesAsync(scene.Member, ids, route => route.Permission == held, $"member holding only {held}");
        }
    }

    [Fact]
    public async Task OpeningAProject_FollowsThePortfoliosVisibility_NotTheOrganizationWideViewAlone()
    {
        var owner = await host.UserAsync(null, ProjectPermissions.View);
        var manager = await host.UserAsync(null, ProjectPermissions.View);
        var member = await host.UserAsync(null, ProjectPermissions.View);
        var outsider = await host.UserAsync(null, ProjectPermissions.View);
        var admin = await host.UserAsync(null, ProjectPermissions.View, ProjectPermissions.ManageAll);
        var project = await host.ProjectAsync(host.Tenant, manager.Id, owner.Id, member.Id);
        var path = $"{Base}/{project}";

        foreach (var (who, caller, expected) in new[]
        {
            ("owner", owner, HttpStatusCode.OK), ("manager", manager, HttpStatusCode.OK), ("team member", member, HttpStatusCode.OK),
            ("whoever manages all", admin, HttpStatusCode.OK),
            ("outsider holding Projects.View", outsider, HttpStatusCode.NotFound),
        })
        {
            Assert.True(expected == (await host.SendAsync(caller, HttpMethod.Get, path)).StatusCode, $"{who} opening the project");
        }
    }
}
