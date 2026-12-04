using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Nexus.TaskManagement.Endpoints;
using Nexus.TaskManagement.Permissions;
using Microsoft.Extensions.DependencyInjection;
using Nexus.TaskManagement.Application.Insights;
using NexusCore.Application;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

/// <summary>
/// The manager insights are commercial-only. These tests prove the routes exist only where the host turns
/// their feature on, that a host without any edition service maps none of them, and (below) that what they
/// return respects who may see which task.
/// </summary>
public sealed class InsightsGatingTests
{
    private const string Prefix = "/api/task-management/insights";

    private static IReadOnlyList<string> Routes(bool editionService, params (string Key, string Value)[] values)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value));
        if (editionService)
        {
            builder.Services.AddApplication();
        }

        // Only so the routes can be listed (their parameters are resolved from services); never called.
        builder.Services.AddScoped<ITaskInsightsService, NoInsights>();
        builder.Services.AddScoped<ITaskAuditFeed, NoInsights>();

        var app = builder.Build();
        app.MapTaskInsightsEndpoints();
        return ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText ?? "")
            .Where(route => route.StartsWith(Prefix, StringComparison.Ordinal)).OrderBy(route => route).ToList();
    }

    [Fact]
    public void AHostWithoutTheEdition_MapsNoInsightsRoute()
    {
        Assert.Empty(Routes(editionService: true));
    }

    [Fact]
    public void AHostWithNoEditionServiceAtAll_MapsNoInsightsRoute_EvenWithTheCommercialSetting()
    {
        Assert.Empty(Routes(editionService: false, ("Edition:Commercial", "true")));
    }

    [Fact]
    public void TheCommercialHost_MapsAllThree()
    {
        Assert.Equal([$"{Prefix}/changes", $"{Prefix}/dependency-graph", $"{Prefix}/overview"], Routes(true, ("Edition:Commercial", "true")));
    }

    [Fact]
    public void EachFeature_CanBeGivenOnItsOwn()
    {
        Assert.Equal([$"{Prefix}/changes"], Routes(true, ("Edition:Features:AuditTrail", "true")));
        Assert.Equal([$"{Prefix}/overview"], Routes(true, ("Edition:Features:ExecutiveDashboard", "true")));
        Assert.Equal([$"{Prefix}/dependency-graph"], Routes(true, ("Edition:Features:TaskPlanning", "true")));
    }

    [Fact]
    public void ACommercialHost_CanSwitchOneOff()
    {
        var routes = Routes(true, ("Edition:Commercial", "true"), ("Edition:Features:ExecutiveDashboard", "false"));
        Assert.DoesNotContain($"{Prefix}/overview", routes);
        Assert.Contains($"{Prefix}/changes", routes);
    }
}

internal sealed class NoInsights : ITaskInsightsService, ITaskAuditFeed
{
    public Task<Result<DependencyGraphDto>> GetDependencyGraphAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<Result<InsightsOverviewDto>> GetOverviewAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<Result<PagedResult<AuditFeedEntryDto>>> ListAsync(AuditFeedQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
}

public sealed class InsightsEndpointsTests(AccessControlTests.Host host) : IClassFixture<AccessControlTests.Host>
{
    private const string Prefix = "/api/task-management/insights";

    private static readonly string[] Member =
    [
        TaskManagementPermissions.View, TaskManagementPermissions.Create, TaskManagementPermissions.Edit,
        TaskManagementPermissions.Delete, TaskManagementPermissions.Assign, NexusCore.Application.Editions.CommercialPermissions.ViewDashboard,
    ];

    [Fact]
    public async Task TheDashboard_NeedsItsOwnPermission_NotJustTheTaskPermissions()
    {
        var plain = await host.UserAsync(host.TenantA, Member.Where(p => p != NexusCore.Application.Editions.CommercialPermissions.ViewDashboard).ToArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(plain, HttpMethod.Get, $"{Prefix}/overview")).StatusCode);
        var allowed = await host.UserAsync(host.TenantA, Member);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(allowed, HttpMethod.Get, $"{Prefix}/overview")).StatusCode);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private async Task<Guid> CreateAsync(AccessControlTests.Caller caller, string title, string dueDate)
    {
        var response = await host.SendAsync(caller, HttpMethod.Post, "/api/task-management/tasks",
            new { title, dueDate, priority = "Medium", isProject = false, assignedUserId = caller.Id });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private async Task CompleteAsync(AccessControlTests.Caller caller, Guid id) =>
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(caller, HttpMethod.Patch, $"/api/task-management/tasks/{id}/status", new { status = "Completed" })).StatusCode);

    private async Task<JsonElement> OverviewAsync(AccessControlTests.Caller caller)
    {
        var response = await host.SendAsync(caller, HttpMethod.Get, $"{Prefix}/overview");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Json(response);
    }

    [Fact]
    public async Task Overview_CountsOpenOverdueAndOnTime_ForWhatTheCallerMaySee()
    {
        var owner = await host.UserAsync(host.TenantA, Member);
        var manager = await host.UserAsync(host.TenantA, [.. Member, TaskManagementPermissions.ManageAll]);
        var before = await OverviewAsync(manager);

        await CreateAsync(owner, "Late and open", "2020-01-01");
        await CreateAsync(owner, "Open, not due", "2031-01-01");
        var onTime = await CreateAsync(owner, "Done early", "2031-01-01");
        var late = await CreateAsync(owner, "Done late", "2020-01-01");
        await CompleteAsync(owner, onTime);
        await CompleteAsync(owner, late);

        var after = await OverviewAsync(manager);
        int Delta(string name) => after.GetProperty(name).GetInt32() - before.GetProperty(name).GetInt32();
        Assert.Equal(2, Delta("open"));
        Assert.Equal(1, Delta("overdue"));
        Assert.Equal(2, Delta("completed90Days"));
        Assert.Equal(1, Delta("onTime90Days"));
        Assert.Equal(8, after.GetProperty("trend").GetArrayLength());
        Assert.Contains(after.GetProperty("mostOverdue").EnumerateArray(), p => p.GetProperty("userId").GetGuid() == owner.Id && p.GetProperty("overdue").GetInt32() >= 1);

        // Someone with no access to those tasks counts none of them; another organization neither.
        var outsider = await host.UserAsync(host.TenantA, Member);
        Assert.Equal(0, (await OverviewAsync(outsider)).GetProperty("open").GetInt32());
        var otherOrg = await host.UserAsync(host.TenantB, [.. Member, TaskManagementPermissions.ManageAll]);
        Assert.Equal(0, (await OverviewAsync(otherOrg)).GetProperty("open").GetInt32());
    }

    [Fact]
    public async Task DependencyGraph_HasOnlyTheLinksBetweenTasksTheCallerMaySee()
    {
        var owner = await host.UserAsync(host.TenantA, Member);
        var other = await host.UserAsync(host.TenantA, Member);
        var first = await CreateAsync(owner, "First", "2031-01-01");
        var second = await CreateAsync(owner, "Second", "2031-02-01");
        var link = await host.SendAsync(owner, HttpMethod.Post, $"/api/task-management/tasks/{second}/dependencies", new { blockedByTaskId = first });
        Assert.Equal(HttpStatusCode.OK, link.StatusCode);

        var mine = await host.SendAsync(owner, HttpMethod.Get, $"{Prefix}/dependency-graph");
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        Assert.Contains((await Json(mine)).GetProperty("edges").EnumerateArray(),
            e => e.GetProperty("taskId").GetGuid() == second && e.GetProperty("blockedByTaskId").GetGuid() == first);

        var theirs = await Json(await host.SendAsync(other, HttpMethod.Get, $"{Prefix}/dependency-graph"));
        Assert.DoesNotContain(theirs.GetProperty("edges").EnumerateArray(), e => e.GetProperty("taskId").GetGuid() == second);
        var otherOrg = await host.UserAsync(host.TenantB, [.. Member, TaskManagementPermissions.ManageAll]);
        var foreign = await Json(await host.SendAsync(otherOrg, HttpMethod.Get, $"{Prefix}/dependency-graph"));
        Assert.DoesNotContain(foreign.GetProperty("edges").EnumerateArray(), e => e.GetProperty("taskId").GetGuid() == second);
    }

    [Fact]
    public async Task Changes_NeedTheAuditPermission_AndStayInsideTheOrganization()
    {
        var owner = await host.UserAsync(host.TenantA, Member);
        var id = await CreateAsync(owner, "Audited task", "2031-03-01");
        await CompleteAsync(owner, id);

        // An ordinary member may not read it; an anonymous caller neither.
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(owner, HttpMethod.Get, $"{Prefix}/changes")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.SendAsync(null, HttpMethod.Get, $"{Prefix}/changes")).StatusCode);

        var page = await Json(await host.SendAsync(host.Admin, HttpMethod.Get, $"{Prefix}/changes?pageSize=100&search=Status"));
        var entry = Assert.Single(page.GetProperty("items").EnumerateArray(),
            e => e.GetProperty("entityId").GetString() == id.ToString() && e.GetProperty("action").GetString() == "Status changed");
        Assert.Equal("Audited task", entry.GetProperty("taskTitle").GetString());
        Assert.Contains("Completed", entry.GetProperty("details").GetString());
        Assert.Equal(owner.Id, entry.GetProperty("userId").GetGuid());

        // The other organization's administrator never sees it.
        var foreign = await Json(await host.SendAsync(host.AdminB, HttpMethod.Get, $"{Prefix}/changes?pageSize=100"));
        Assert.DoesNotContain(foreign.GetProperty("items").EnumerateArray(), e => e.GetProperty("entityId").GetString() == id.ToString());

        // Filters: by person, and a search that matches nothing.
        var byPerson = await Json(await host.SendAsync(host.Admin, HttpMethod.Get, $"{Prefix}/changes?userId={owner.Id}&pageSize=100"));
        Assert.All(byPerson.GetProperty("items").EnumerateArray(), e => Assert.Equal(owner.Id, e.GetProperty("userId").GetGuid()));
        var none = await Json(await host.SendAsync(host.Admin, HttpMethod.Get, $"{Prefix}/changes?search=no-such-text-anywhere"));
        Assert.Equal(0, none.GetProperty("totalCount").GetInt32());
    }
}
