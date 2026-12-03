using System.Net;
using Nexus.Integrations.ProjectAccess.Permissions;

namespace Nexus.CompositionTests;

/// <summary>One route of a module tested route by route, with the permission it needs in the project.</summary>
/// <param name="ListsAcrossProjects">A list across projects: refused projects are left out (an empty list), not refused outright.</param>
public sealed record ProjectRoute<TIds>(string Permission, HttpMethod Method, Func<TIds, string> Path, Func<TIds, object?> Body, bool ListsAcrossProjects = false);

/// <summary>Runs a module's route table against the HTTP test host and checks each route's answer for the caller's permissions.</summary>
internal static class ProjectRouteTable
{
    /// <summary>Runs every route as <paramref name="caller"/>; <paramref name="allowed"/> says which routes the caller may use in the project.</summary>
    public static async Task AssertAsync<TIds>(
        ProjectRolesHost host, PmCaller caller, TIds ids, IEnumerable<ProjectRoute<TIds>> routes, Func<ProjectRoute<TIds>, bool> allowed, string who)
    {
        foreach (var route in routes)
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

    /// <summary>Creates through a route and answers the new item's id.</summary>
    /// <param name="wrapper">The property the created item sits in, for a route that answers with more than the item.</param>
    public static async Task<Guid> CreatedAsync(ProjectRolesHost host, PmCaller by, string path, object body, string? wrapper = null)
    {
        var response = await host.SendAsync(by, HttpMethod.Post, path, body);
        Assert.True(response.IsSuccessStatusCode, $"seeding {path}: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var json = await host.JsonAsync(response);
        return (wrapper is null ? json : json.GetProperty(wrapper)).GetProperty("id").GetGuid();
    }

    /// <summary>Gives the organization's member role exactly <paramref name="permission"/> (its template is the organization's own).</summary>
    public static async Task MemberHoldsOnlyAsync(ProjectRolesHost host, Guid tenant, string permission)
    {
        var templates = await host.UserAsync(tenant, ProjectAccessPermissions.ManageTemplates);
        var saved = await host.SendAsync(templates, HttpMethod.Put, "/api/project-management/access/templates/Member", new { permissionNames = new[] { permission } });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
    }
}
