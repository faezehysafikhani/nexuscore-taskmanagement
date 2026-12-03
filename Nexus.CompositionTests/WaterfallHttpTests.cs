using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Nexus.Integrations.ProjectAccess.Permissions;
using Nexus.ProjectManagement.Core.Permissions;
using Nexus.ProjectManagement.Waterfall.Permissions;

namespace Nexus.CompositionTests;

/// <summary>
/// The waterfall schedule over HTTP, route by route: each route asks for its own permission in the project. Every role is checked on every
/// route, and for each permission a member whose template holds only that permission may use exactly that permission's routes.
/// </summary>
public sealed class WaterfallHttpTests(ProjectRolesEnabledHost host) : IClassFixture<ProjectRolesEnabledHost>
{
    private const string Base = "/api/project-management/waterfall";

    /// <summary>Every route Waterfall maps, relative to its base (the safety net compares it with what is mapped).</summary>
    public static readonly string[] KnownRoutes =
    [
        "GET /activities", "GET /activities/{id:guid}", "POST /activities", "PUT /activities/{id:guid}", "PUT /activities/{id:guid}/progress",
        "PUT /activities/{id:guid}/actual-progress", "DELETE /activities/{id:guid}", "POST /activities/{id:guid}/submit-for-approval",
        "POST /activities/generate-wbs",
        "GET /dependencies", "POST /dependencies", "PUT /dependencies/predecessor", "PUT /dependencies/{id:guid}", "DELETE /dependencies/{id:guid}",
        "GET /progress-submissions", "POST /progress-submissions/for-projects", "POST /progress-submissions",
        "PUT /progress-submissions/{id:guid}/confirmed-progress",
        "GET /msproject/export", "POST /msproject/import",
        "GET /s-curve", "GET /progress-snapshots", "POST /progress-snapshots", "DELETE /progress-snapshots/{id:guid}",
        "GET /baselines", "GET /baselines/{id:guid}", "GET /baselines/{id:guid}/variance", "POST /baselines", "DELETE /baselines/{id:guid}",
        "GET /schedule", "GET /schedule/plan", "POST /schedule/plans", "POST /schedule/apply",
        "GET /settings", "POST /settings/for-projects", "PUT /settings",
    ];

    /// <summary>What a test acts on: the project and one of each item, put there by an administrator.</summary>
    private sealed record Ids(Guid Tenant, Guid Project, Guid ActivityA, Guid ActivityB, Guid Dependency, Guid Baseline, Guid Snapshot, Guid Submission);

    /// <param name="ListsAcrossProjects">A list across projects: refused projects are left out (an empty list), not refused outright.</param>
    private sealed record Route(string Permission, HttpMethod Method, Func<Ids, string> Path, Func<Ids, object?> Body, bool ListsAcrossProjects = false);

    private static readonly DateOnly Start = new(2026, 10, 1);

    private static object Activity(Ids ids, string name) => new
    {
        tenantId = ids.Tenant, projectId = ids.Project, name, startDate = Start, endDate = Start.AddDays(9), durationDays = 10, weight = 10,
    };

    private static MultipartFormDataContent MsProjectFile()
    {
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes("<Project xmlns=\"http://schemas.microsoft.com/project\"></Project>"));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        return new MultipartFormDataContent { { file, "file", "plan.xml" } };
    }

    /// <summary>Every route with the permission it needs; the reads first, the deletions last (they remove what the others use).</summary>
    private static readonly Route[] Routes =
    [
        new(WaterfallPermissions.View, HttpMethod.Get, i => $"{Base}/activities?projectId={i.Project}", _ => null),
        new(WaterfallPermissions.View, HttpMethod.Get, i => $"{Base}/activities/{i.ActivityA}", _ => null),
        new(WaterfallPermissions.View, HttpMethod.Get, i => $"{Base}/dependencies?projectId={i.Project}", _ => null),
        new(WaterfallPermissions.View, HttpMethod.Get, i => $"{Base}/progress-submissions?projectId={i.Project}", _ => null),
        new(WaterfallPermissions.View, HttpMethod.Get, i => $"{Base}/progress-submissions?activityId={i.ActivityA}", _ => null),
        new(WaterfallPermissions.View, HttpMethod.Post, _ => $"{Base}/progress-submissions/for-projects", i => new { projectIds = new[] { i.Project } }, ListsAcrossProjects: true),
        new(WaterfallPermissions.View, HttpMethod.Get, i => $"{Base}/msproject/export?projectId={i.Project}", _ => null),
        new(WaterfallPermissions.View, HttpMethod.Get, i => $"{Base}/s-curve?projectId={i.Project}", _ => null),
        new(WaterfallPermissions.View, HttpMethod.Get, i => $"{Base}/progress-snapshots?projectId={i.Project}", _ => null),
        new(WaterfallPermissions.View, HttpMethod.Get, i => $"{Base}/baselines?projectId={i.Project}", _ => null),
        new(WaterfallPermissions.View, HttpMethod.Get, i => $"{Base}/baselines/{i.Baseline}", _ => null),
        new(WaterfallPermissions.View, HttpMethod.Get, i => $"{Base}/baselines/{i.Baseline}/variance", _ => null),
        new(WaterfallPermissions.View, HttpMethod.Get, i => $"{Base}/schedule?projectId={i.Project}", _ => null),
        new(WaterfallPermissions.View, HttpMethod.Get, i => $"{Base}/schedule/plan?projectId={i.Project}", _ => null),
        new(WaterfallPermissions.View, HttpMethod.Post, _ => $"{Base}/schedule/plans", i => new { projectIds = new[] { i.Project } }, ListsAcrossProjects: true),
        new(WaterfallPermissions.View, HttpMethod.Get, i => $"{Base}/settings?projectId={i.Project}", _ => null),
        new(WaterfallPermissions.View, HttpMethod.Post, _ => $"{Base}/settings/for-projects", i => new { projectIds = new[] { i.Project } }, ListsAcrossProjects: true),

        new(WaterfallPermissions.Create, HttpMethod.Post, _ => $"{Base}/activities", i => Activity(i, "New activity")),
        new(WaterfallPermissions.Create, HttpMethod.Post, i => $"{Base}/activities/generate-wbs?projectId={i.Project}&projectGoal=x", _ => null),

        new(WaterfallPermissions.Edit, HttpMethod.Put, i => $"{Base}/activities/{i.ActivityA}", i => new { name = "Changed", weight = 10 }),
        new(WaterfallPermissions.Edit, HttpMethod.Put, i => $"{Base}/activities/{i.ActivityA}/progress", _ => new { plannedProgress = 20, actualProgress = 10 }),
        new(WaterfallPermissions.Edit, HttpMethod.Put, i => $"{Base}/activities/{i.ActivityA}/actual-progress", _ => new { actualProgress = 15 }),
        new(WaterfallPermissions.Edit, HttpMethod.Put, i => $"{Base}/progress-submissions/{i.Submission}/confirmed-progress", _ => new { progress = 12 }),

        new(WaterfallPermissions.Submit, HttpMethod.Post, i => $"{Base}/activities/{i.ActivityA}/submit-for-approval", _ => null),
        new(WaterfallPermissions.SubmitProgress, HttpMethod.Post, _ => $"{Base}/progress-submissions",
            i => new { tenantId = i.Tenant, projectId = i.Project, activityId = i.ActivityA, progress = 30 }),

        new(WaterfallPermissions.ManageSchedule, HttpMethod.Post, _ => $"{Base}/dependencies",
            i => new { tenantId = i.Tenant, projectId = i.Project, predecessorActivityId = i.ActivityA, successorActivityId = i.ActivityB }),
        new(WaterfallPermissions.ManageSchedule, HttpMethod.Put, i => $"{Base}/dependencies/{i.Dependency}", _ => new { type = "FinishToStart", lagDays = 2 }),
        new(WaterfallPermissions.ManageSchedule, HttpMethod.Post, _ => $"{Base}/progress-snapshots", i => new { tenantId = i.Tenant, projectId = i.Project, note = "week" }),
        new(WaterfallPermissions.ManageSchedule, HttpMethod.Post, _ => $"{Base}/baselines", i => new { tenantId = i.Tenant, projectId = i.Project, name = "Second" }),
        new(WaterfallPermissions.ManageSchedule, HttpMethod.Post, i => $"{Base}/schedule/apply?projectId={i.Project}", _ => null),
        new(WaterfallPermissions.ManageSchedule, HttpMethod.Put, _ => $"{Base}/settings",
            i => new { tenantId = i.Tenant, projectId = i.Project, weighting = "Manual", timeFactor = 0, costFactor = 0, complexityFactor = 0, plannedProgress = "Stored" }),
        new(WaterfallPermissions.ManageSchedule, HttpMethod.Post, i => $"{Base}/msproject/import?projectId={i.Project}", _ => MsProjectFile()),
        new(WaterfallPermissions.ManageSchedule, HttpMethod.Put, _ => $"{Base}/dependencies/predecessor",
            i => new { tenantId = i.Tenant, projectId = i.Project, successorActivityId = i.ActivityB, predecessorActivityId = i.ActivityA }),
        new(WaterfallPermissions.ManageSchedule, HttpMethod.Delete, i => $"{Base}/progress-snapshots/{i.Snapshot}", _ => null),
        new(WaterfallPermissions.ManageSchedule, HttpMethod.Delete, i => $"{Base}/baselines/{i.Baseline}", _ => null),
        new(WaterfallPermissions.ManageSchedule, HttpMethod.Delete, i => $"{Base}/dependencies/{i.Dependency}", _ => null),

        new(WaterfallPermissions.Delete, HttpMethod.Delete, i => $"{Base}/activities/{i.ActivityB}?withSubActivities=true", _ => null),
        new(WaterfallPermissions.Delete, HttpMethod.Delete, i => $"{Base}/activities/{i.ActivityA}", _ => null),
    ];

    /// <param name="wrapper">The property the created item sits in, for a route that answers with more than the item.</param>
    private async Task<Guid> CreatedAsync(PmCaller by, string path, object body, string? wrapper = null)
    {
        var response = await host.SendAsync(by, HttpMethod.Post, path, body);
        Assert.True(response.IsSuccessStatusCode, $"seeding {path}: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var json = await host.JsonAsync(response);
        return (wrapper is null ? json : json.GetProperty(wrapper)).GetProperty("id").GetGuid();
    }

    /// <summary>A project (with the scene's roles) and one of each Waterfall item in it, made by an administrator of the organization.</summary>
    private async Task<(Ids Ids, ProjectRolesScene Scene)> SeedAsync(Guid? tenant = null)
    {
        var tenantId = tenant ?? host.Tenant;
        var scene = await ProjectRolesScene.CreateAsync(host, tenantId);
        var admin = await host.UserAsync(tenantId, ProjectPermissions.ManageAll);
        var draft = new Ids(tenantId, scene.ProjectId, default, default, default, default, default, default);

        var a = await CreatedAsync(admin, $"{Base}/activities", Activity(draft, "Design"));
        var b = await CreatedAsync(admin, $"{Base}/activities", Activity(draft, "Build"));
        var dependency = await CreatedAsync(admin, $"{Base}/dependencies",
            new { tenantId, projectId = scene.ProjectId, predecessorActivityId = a, successorActivityId = b });
        var baseline = await CreatedAsync(admin, $"{Base}/baselines", new { tenantId, projectId = scene.ProjectId, name = "Agreed" }, wrapper: "baseline");
        var snapshot = await CreatedAsync(admin, $"{Base}/progress-snapshots", new { tenantId, projectId = scene.ProjectId, note = "start" });
        var submission = await CreatedAsync(admin, $"{Base}/progress-submissions", new { tenantId, projectId = scene.ProjectId, activityId = a, progress = 10 });
        return (new Ids(tenantId, scene.ProjectId, a, b, dependency, baseline, snapshot, submission), scene);
    }

    /// <summary>Runs every route as <paramref name="caller"/>; <paramref name="allowed"/> says which permissions the caller holds in the project.</summary>
    private async Task AssertRoutesAsync(PmCaller caller, Ids ids, Func<Route, bool> allowed, string who)
    {
        foreach (var route in Routes)
        {
            var response = await host.SendAsync(caller, route.Method, route.Path(ids), route.Body(ids));
            var label = $"{who}: {route.Method} {route.Path(ids)} -> {response.StatusCode}";

            if (allowed(route))
            {
                Assert.True(response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized), label);
                if (route.ListsAcrossProjects)
                {
                    Assert.True((await host.JsonAsync(response)).GetArrayLength() > 0, label + " (empty)");
                }
            }
            else if (route.ListsAcrossProjects)
            {
                Assert.True(response.StatusCode == HttpStatusCode.OK && (await host.JsonAsync(response)).GetArrayLength() == 0, label + " (not left out)");
            }
            else
            {
                Assert.True(response.StatusCode == HttpStatusCode.Forbidden, label);
            }
        }
    }

    [Fact]
    public void TheTableCoversEveryRouteAndEveryPerProjectPermission()
    {
        // Two routes have two rows each: "GET /progress-submissions" (by project and by activity) and "DELETE /activities/{id}" (with and without sub-activities).
        Assert.Equal(KnownRoutes.Length, Routes.Length - 2);
        Assert.Equal(
            WaterfallPermissions.All.Where(p => p.Scope == NexusCore.Application.Identity.Permissions.PermissionScope.Project).Select(p => p.Name).Order(),
            Routes.Select(r => r.Permission).Distinct().Order());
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

        await AssertRoutesAsync(scene.Member, ids, route => route.Permission == WaterfallPermissions.View, "member");
    }

    [Fact]
    public async Task APersonWithNoRole_AndSomeoneHoldingEveryPermissionOrganizationWide_AreRefusedEverywhere()
    {
        var (ids, scene) = await SeedAsync();
        var claimOnly = await host.UserAsync(null, WaterfallPermissions.All.Select(p => p.Name).Where(n => n != WaterfallPermissions.ConfirmProgress).ToArray());

        await AssertRoutesAsync(scene.Outsider, ids, _ => false, "outsider");
        await AssertRoutesAsync(claimOnly, ids, _ => false, "organization-wide grant");
    }

    [Fact]
    public async Task AnApproverWithTheConfirmPermission_MaySetTheConfirmedProgress_AndNothingElse()
    {
        var (ids, _) = await SeedAsync();
        var approver = await host.UserAsync(null, WaterfallPermissions.ConfirmProgress);
        var confirm = Routes.Single(r => r.Path(ids).EndsWith("/confirmed-progress"));

        await AssertRoutesAsync(approver, ids, route => route == confirm, "approver");
    }

    [Fact]
    public async Task EachRoute_NeedsExactlyItsOwnPermission()
    {
        foreach (var held in Routes.Select(r => r.Permission).Distinct())
        {
            // A template is the organization's: a fresh organization whose member role holds only this permission.
            var tenant = await host.NewTenantAsync();
            var (ids, scene) = await SeedAsync(tenant);
            var templates = await host.UserAsync(tenant, ProjectAccessPermissions.ManageTemplates);
            var saved = await host.SendAsync(templates, HttpMethod.Put, "/api/project-management/access/templates/Member", new { permissionNames = new[] { held } });
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

            await AssertRoutesAsync(scene.Member, ids, route => route.Permission == held, $"member holding only {held}");
        }
    }
}
