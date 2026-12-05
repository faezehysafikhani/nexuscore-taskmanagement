using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Nexus.TaskManagement.Permissions;
using NexusCore.Application.Common;
using NexusCore.Application.Editions;
using NexusCore.Application.Security.RateLimiting;
using NexusCore.SharedKernel.Interfaces;

namespace Nexus.Integrations.Plans;

public static class PlanEndpoints
{
    /// <summary>
    /// /api/plans: the plans on sale and the signed-in organization's own plan (anyone signed in); changing a plan or giving the
    /// organization one needs Membership.Manage. Mapped only where the host turns Plans on.
    /// </summary>
    public static IEndpointRouteBuilder MapPlanEndpoints(this IEndpointRouteBuilder app)
    {
        if (!(app.ServiceProvider.GetService<IEditionFeatures>()?.IsEnabled(CommercialFeature.Plans) ?? false))
        {
            return app;
        }

        var group = app.MapGroup("/api/plans").WithTags("Plans").RequireAuthorization()
            .RequireRateLimiting(NexusRateLimitPolicies.AuthenticatedApi);

        group.MapGet("catalog", async (IPlanService s, CancellationToken ct) => Results.Ok(await s.ListAsync(false, ct)));
        group.MapGet("subscription", async (ICurrentUserContext user, IPlanService s, CancellationToken ct) =>
            user.TenantId is { } t ? Results.Ok(await s.GetSubscriptionAsync(t, ct)) : Results.Unauthorized());
        group.MapPut("subscription", async (AssignPlanRequest body, ICurrentUserContext user, IPlanService s, CancellationToken ct) =>
                user.TenantId is { } t ? (await s.AssignAsync(t, body, ct)).ToApiResult() : Results.Unauthorized())
            .RequireAuthorization(TaskManagementPermissions.ManageMembership);

        var admin = group.MapGroup("admin/plans").RequireAuthorization(TaskManagementPermissions.ManageMembership);
        admin.MapGet("", async (IPlanService s, CancellationToken ct) => Results.Ok(await s.ListAsync(true, ct)));
        admin.MapPost("", async (SavePlanRequest body, IPlanService s, CancellationToken ct) => (await s.SaveAsync(null, body, ct)).ToApiResult());
        admin.MapPut("{id:guid}", async (Guid id, SavePlanRequest body, IPlanService s, CancellationToken ct) => (await s.SaveAsync(id, body, ct)).ToApiResult());
        return app;
    }
}
