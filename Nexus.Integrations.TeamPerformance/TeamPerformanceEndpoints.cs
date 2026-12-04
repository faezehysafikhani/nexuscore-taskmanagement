using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Nexus.TaskManagement.Permissions;
using NexusCore.Application.Common;
using NexusCore.Application.Editions;
using NexusCore.Application.Security.RateLimiting;
using NexusCore.SharedKernel.Interfaces;

namespace Nexus.Integrations.TeamPerformance;

public static class TeamPerformanceEndpoints
{
    /// <summary>
    /// GET /api/team-performance (feature PerformanceReport) and GET /api/team-attention (feature Escalation): how the caller's
    /// subordinates are doing and which of their tasks need attention. Each is mapped only where the host turns its feature on;
    /// a host with no edition service maps nothing. Both need Tasks.View, and the people are decided by the organization structure.
    /// </summary>
    public static IEndpointRouteBuilder MapTeamPerformanceEndpoints(this IEndpointRouteBuilder app)
    {
        var features = app.ServiceProvider.GetService<IEditionFeatures>();
        bool On(string feature) => features?.IsEnabled(feature) ?? false;

        if (On(CommercialFeature.PerformanceReport))
        {
            app.MapGet("/api/team-performance", async (bool? includeIndirect, int? days, ICurrentUserContext user, ITeamPerformanceService s, CancellationToken ct) =>
                    user is { TenantId: { } t, UserId: { } me } ? (await s.GetPerformanceAsync(t, me, includeIndirect ?? true, days ?? 90, ct)).ToApiResult() : Results.Unauthorized())
                .WithTags("Team performance").RequireAuthorization(TaskManagementPermissions.View).RequireAuthorization(CommercialPermissions.ViewTeamPerformance).RequireRateLimiting(NexusRateLimitPolicies.AuthenticatedApi)
                .WithSummary("How the people below the caller are doing: completed, on time, late, returned from review");
        }

        if (On(CommercialFeature.Escalation))
        {
            app.MapGet("/api/team-attention", async (bool? includeIndirect, int? overdueDays, int? idleDays, int? reviewDays, ICurrentUserContext user, ITeamPerformanceService s, CancellationToken ct) =>
                    user is { TenantId: { } t, UserId: { } me } ? (await s.GetAttentionAsync(t, me, includeIndirect ?? true, overdueDays ?? 1, idleDays ?? 7, reviewDays ?? 3, ct)).ToApiResult() : Results.Unauthorized())
                .WithTags("Team performance").RequireAuthorization(TaskManagementPermissions.View).RequireAuthorization(CommercialPermissions.ViewTeamAttention).RequireRateLimiting(NexusRateLimitPolicies.AuthenticatedApi)
                .WithSummary("Tasks of the people below the caller that need attention: overdue, idle, stuck in review, due soon and not started");
        }

        return app;
    }
}
