using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Nexus.TaskManagement.Permissions;
using NexusCore.Application.Common;
using NexusCore.Application.Editions;
using NexusCore.Application.Security.RateLimiting;
using NexusCore.SharedKernel.Interfaces;

namespace Nexus.Integrations.TeamCapacity;

public static class TeamCapacityEndpoints
{
    /// <summary>
    /// GET /api/team-capacity - how full each person below the caller is (needs Tasks.View; the people are decided by the
    /// organization structure, so nobody sees anyone but their own subordinates). Mapped only where the host turns the
    /// TeamCapacity feature on; a host with no edition service maps nothing.
    /// </summary>
    public static IEndpointRouteBuilder MapTeamCapacityEndpoints(this IEndpointRouteBuilder app)
    {
        if (!(app.ServiceProvider.GetService<IEditionFeatures>()?.IsEnabled(CommercialFeature.TeamCapacity) ?? false))
        {
            return app;
        }

        app.MapGroup("/api/team-capacity").WithTags("Team capacity")
            .RequireAuthorization(TaskManagementPermissions.View)
            .RequireAuthorization(CommercialPermissions.ViewTeamCapacity)
            .RequireRateLimiting(NexusRateLimitPolicies.AuthenticatedApi)
            .MapGet("", async (bool? includeIndirect, int? weeks, int? weeklyCapacityMinutes, ICurrentUserContext user, ITeamCapacityService service, CancellationToken ct) =>
                user is { TenantId: { } tenant, UserId: { } me }
                    ? (await service.GetAsync(tenant, me, new TeamCapacityQuery(includeIndirect ?? true, weeks ?? 1, weeklyCapacityMinutes), ct)).ToApiResult()
                    : Results.Unauthorized())
            .WithSummary("The people below the caller: open work, remaining estimated time, capacity and room left");
        return app;
    }
}
