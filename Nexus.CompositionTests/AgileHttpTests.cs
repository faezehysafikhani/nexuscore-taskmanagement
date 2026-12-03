using Nexus.ProjectManagement.Agile.Permissions;
using Nexus.ProjectManagement.Core.Permissions;
using NexusCore.Application.Identity.Permissions;

namespace Nexus.CompositionTests;

/// <summary>
/// Agile planning over HTTP, route by route: each route asks for its own permission in the project. Every role is checked on every
/// route, and for each permission a member whose template holds only that permission may use exactly that permission's routes.
/// </summary>
public sealed class AgileHttpTests(ProjectRolesEnabledHost host) : IClassFixture<ProjectRolesEnabledHost>
{
    private const string Base = "/api/project-management/agile";

    /// <summary>Every route Agile maps, relative to its base (the safety net compares it with what is mapped).</summary>
    public static readonly string[] KnownRoutes =
    [
        "GET /board", "GET /backlog", "GET /velocity", "GET /sprint-progress",
        "GET /tasks", "POST /tasks/for-projects", "GET /tasks/{id:guid}", "POST /tasks", "PUT /tasks/{id:guid}", "PUT /tasks/{id:guid}/status",
        "DELETE /tasks/{id:guid}", "POST /tasks/{id:guid}/submit-for-approval", "POST /tasks/generate",
        "POST /tasks/{id:guid}/move", "PUT /tasks/{id:guid}/estimate",
        "GET /tasks/{id:guid}/checklist", "POST /tasks/{id:guid}/checklist", "PUT /tasks/{id:guid}/checklist/{itemId:guid}",
        "DELETE /tasks/{id:guid}/checklist/{itemId:guid}",
        "GET /status-submissions", "POST /status-submissions/for-projects", "POST /status-submissions",
        "GET /sprints", "POST /sprints/for-projects", "GET /sprints/{id:guid}", "GET /sprints/{id:guid}/burn", "PUT /sprints/count", "POST /sprints",
        "PUT /sprints/{id:guid}", "POST /sprints/{id:guid}/start", "POST /sprints/{id:guid}/complete", "DELETE /sprints/{id:guid}",
        "POST /sprints/{id:guid}/tasks", "DELETE /sprints/{id:guid}/tasks/{taskId:guid}",
    ];

    /// <summary>What a test acts on: the project and one of each item, put there by an administrator.</summary>
    public sealed record Ids(Guid Tenant, Guid Project, Guid TaskA, Guid TaskB, Guid Sprint, Guid ChecklistItem);

    private static readonly DateOnly Start = new(2026, 10, 1);

    private static object Task(Ids ids, string title) => new { tenantId = ids.Tenant, projectId = ids.Project, title, priority = "Medium" };

    /// <summary>Every route with the permission it needs; the reads first, the deletions last (they remove what the others use).</summary>
    private static readonly ProjectRoute<Ids>[] Routes =
    [
        new(AgilePermissions.View, HttpMethod.Get, i => $"{Base}/board?projectId={i.Project}", _ => null),
        new(AgilePermissions.View, HttpMethod.Get, i => $"{Base}/backlog?projectId={i.Project}", _ => null),
        new(AgilePermissions.View, HttpMethod.Get, i => $"{Base}/velocity?projectId={i.Project}", _ => null),
        new(AgilePermissions.View, HttpMethod.Get, i => $"{Base}/sprint-progress?projectId={i.Project}", _ => null),
        new(AgilePermissions.View, HttpMethod.Get, i => $"{Base}/tasks?projectId={i.Project}", _ => null),
        new(AgilePermissions.View, HttpMethod.Post, _ => $"{Base}/tasks/for-projects", i => new { projectIds = new[] { i.Project } }, ListsAcrossProjects: true),
        new(AgilePermissions.View, HttpMethod.Get, i => $"{Base}/tasks/{i.TaskA}", _ => null),
        new(AgilePermissions.View, HttpMethod.Get, i => $"{Base}/tasks/{i.TaskA}/checklist", _ => null),
        new(AgilePermissions.View, HttpMethod.Get, i => $"{Base}/status-submissions?taskId={i.TaskA}", _ => null),
        new(AgilePermissions.View, HttpMethod.Post, _ => $"{Base}/status-submissions/for-projects", i => new { projectIds = new[] { i.Project } }, ListsAcrossProjects: true),
        new(AgilePermissions.View, HttpMethod.Get, i => $"{Base}/sprints?projectId={i.Project}", _ => null),
        new(AgilePermissions.View, HttpMethod.Post, _ => $"{Base}/sprints/for-projects", i => new { projectIds = new[] { i.Project } }, ListsAcrossProjects: true),
        new(AgilePermissions.View, HttpMethod.Get, i => $"{Base}/sprints/{i.Sprint}", _ => null),
        new(AgilePermissions.View, HttpMethod.Get, i => $"{Base}/sprints/{i.Sprint}/burn", _ => null),

        new(AgilePermissions.Create, HttpMethod.Post, _ => $"{Base}/tasks", i => Task(i, "New task")),
        new(AgilePermissions.Create, HttpMethod.Post, i => $"{Base}/tasks/generate?projectId={i.Project}&projectGoal=x", _ => null),

        new(AgilePermissions.Edit, HttpMethod.Put, i => $"{Base}/tasks/{i.TaskA}", _ => new { title = "Changed", priority = "High" }),
        new(AgilePermissions.Edit, HttpMethod.Put, i => $"{Base}/tasks/{i.TaskA}/estimate", _ => new { storyPoints = 3 }),
        new(AgilePermissions.Edit, HttpMethod.Post, i => $"{Base}/tasks/{i.TaskA}/checklist", _ => new { text = "Review" }),
        new(AgilePermissions.Edit, HttpMethod.Put, i => $"{Base}/tasks/{i.TaskA}/checklist/{i.ChecklistItem}", _ => new { text = "Write tests", isDone = true }),
        new(AgilePermissions.Edit, HttpMethod.Post, i => $"{Base}/tasks/{i.TaskA}/move", _ => new { status = "InProgress" }),
        new(AgilePermissions.Edit, HttpMethod.Put, i => $"{Base}/tasks/{i.TaskA}/status", _ => new { status = "ToDo" }),

        new(AgilePermissions.Submit, HttpMethod.Post, i => $"{Base}/tasks/{i.TaskA}/submit-for-approval", _ => null),
        new(AgilePermissions.SubmitStatus, HttpMethod.Post, _ => $"{Base}/status-submissions",
            i => new { tenantId = i.Tenant, projectId = i.Project, taskId = i.TaskA, status = "Done" }),

        new(AgilePermissions.ManageSprints, HttpMethod.Put, _ => $"{Base}/sprints/count", i => new { tenantId = i.Tenant, projectId = i.Project, count = 2 }),
        new(AgilePermissions.ManageSprints, HttpMethod.Post, _ => $"{Base}/sprints", i => new { tenantId = i.Tenant, projectId = i.Project, name = "Sprint X" }),
        new(AgilePermissions.ManageSprints, HttpMethod.Put, i => $"{Base}/sprints/{i.Sprint}", _ => new { name = "Changed" }),
        new(AgilePermissions.ManageSprints, HttpMethod.Post, i => $"{Base}/sprints/{i.Sprint}/tasks", i => new { taskIds = new[] { i.TaskB } }),
        new(AgilePermissions.ManageSprints, HttpMethod.Delete, i => $"{Base}/sprints/{i.Sprint}/tasks/{i.TaskB}", _ => null),
        new(AgilePermissions.ManageSprints, HttpMethod.Post, i => $"{Base}/sprints/{i.Sprint}/start", _ => new { startDate = Start, endDate = Start.AddDays(13) }),
        new(AgilePermissions.ManageSprints, HttpMethod.Post, i => $"{Base}/sprints/{i.Sprint}/complete", _ => new { }),
        new(AgilePermissions.ManageSprints, HttpMethod.Delete, i => $"{Base}/sprints/{i.Sprint}", _ => null),

        new(AgilePermissions.Edit, HttpMethod.Delete, i => $"{Base}/tasks/{i.TaskA}/checklist/{i.ChecklistItem}", _ => null),
        new(AgilePermissions.Delete, HttpMethod.Delete, i => $"{Base}/tasks/{i.TaskB}", _ => null),
        new(AgilePermissions.Delete, HttpMethod.Delete, i => $"{Base}/tasks/{i.TaskA}", _ => null),
    ];

    /// <summary>A project (with the scene's roles) and one of each Agile item in it, made by an administrator of the organization.</summary>
    private async Task<(Ids Ids, ProjectRolesScene Scene)> SeedAsync(Guid? tenant = null)
    {
        var tenantId = tenant ?? host.Tenant;
        var scene = await ProjectRolesScene.CreateAsync(host, tenantId);
        var admin = await host.UserAsync(tenantId, ProjectPermissions.ManageAll);
        var draft = new Ids(tenantId, scene.ProjectId, default, default, default, default);

        var a = await ProjectRouteTable.CreatedAsync(host, admin, $"{Base}/tasks", Task(draft, "Design"));
        var b = await ProjectRouteTable.CreatedAsync(host, admin, $"{Base}/tasks", Task(draft, "Build"));
        var sprint = await ProjectRouteTable.CreatedAsync(host, admin, $"{Base}/sprints",
            new { tenantId, projectId = scene.ProjectId, name = "Sprint 1", startDate = Start, endDate = Start.AddDays(13) });
        var item = await ProjectRouteTable.CreatedAsync(host, admin, $"{Base}/tasks/{a}/checklist", new { text = "Write tests" });
        await ProjectRouteTable.CreatedAsync(host, admin, $"{Base}/status-submissions", new { tenantId, projectId = scene.ProjectId, taskId = a, status = "InProgress" });
        return (new Ids(tenantId, scene.ProjectId, a, b, sprint, item), scene);
    }

    private Task AssertRoutesAsync(PmCaller caller, Ids ids, Func<ProjectRoute<Ids>, bool> allowed, string who) =>
        ProjectRouteTable.AssertAsync(host, caller, ids, Routes, allowed, who);

    [Fact]
    public void TheTableCoversEveryRouteAndEveryPermission()
    {
        // "DELETE /tasks/{id}" has two rows (both tasks are removed at the end).
        Assert.Equal(KnownRoutes.Length, Routes.Length - 1);
        Assert.Equal(AgilePermissions.All.Select(p => p.Name).Order(), Routes.Select(r => r.Permission).Distinct().Order());
        Assert.All(AgilePermissions.All, permission => Assert.Equal(PermissionScope.Project, permission.Scope));
    }

    [Fact]
    public async Task TheManager_UsesEveryRoute_WithNoOrganizationWidePermission()
    {
        var (ids, scene) = await SeedAsync();

        await AssertRoutesAsync(scene.Manager, ids, _ => true, "manager");
    }

    [Fact]
    public async Task ATeamMember_MayOnlyLook_ByDefault()
    {
        var (ids, scene) = await SeedAsync();

        await AssertRoutesAsync(scene.Member, ids, route => route.Permission == AgilePermissions.View, "member");
    }

    [Fact]
    public async Task APersonWithNoRole_AndSomeoneHoldingEveryPermissionOrganizationWide_AreRefusedEverywhere()
    {
        var (ids, scene) = await SeedAsync();
        var claimOnly = await host.UserAsync(null, AgilePermissions.All.Select(p => p.Name).ToArray());

        await AssertRoutesAsync(scene.Outsider, ids, _ => false, "outsider");
        await AssertRoutesAsync(claimOnly, ids, _ => false, "organization-wide grant");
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
    public async Task WhoIsResponsibleForATask_SendsItsStatus_ButNotAnothersAndNothingElse()
    {
        var (ids, scene) = await SeedAsync();
        var admin = await host.UserAsync(ids.Tenant, ProjectPermissions.ManageAll);
        var own = await ProjectRouteTable.CreatedAsync(host, admin, $"{Base}/tasks",
            new { tenantId = ids.Tenant, projectId = ids.Project, title = "Mine", priority = "Medium", responsibleUserId = scene.Member.Id });
        object Submit(Guid task) => new { tenantId = ids.Tenant, projectId = ids.Project, taskId = task, status = "InProgress" };

        Assert.NotEqual(System.Net.HttpStatusCode.Forbidden, (await host.SendAsync(scene.Member, HttpMethod.Post, $"{Base}/status-submissions", Submit(own))).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await host.SendAsync(scene.Member, HttpMethod.Post, $"{Base}/status-submissions", Submit(ids.TaskA))).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await host.SendAsync(scene.Member, HttpMethod.Put, $"{Base}/tasks/{own}", new { title = "Renamed", priority = "High" })).StatusCode);
    }
}
