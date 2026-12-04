using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Nexus.TaskManagement.Application.Insights;
using Nexus.TaskManagement.Permissions;
using NexusCore.Application.Common;
using NexusCore.Application.Editions;
using NexusCore.Application.Identity.Permissions;
using NexusCore.Application.Security.RateLimiting;

namespace Nexus.TaskManagement.Endpoints;

/// <summary>
/// Manager insights of the commercial edition. Each route is mapped only where the host turns
/// its feature on; a host without it answers 404. A host that has no edition service at all
/// maps nothing (unlike <c>Allows</c>, which treats a missing gate as "on"), so these can never
/// appear on a host that did not ask for them.
/// </summary>
public static class TaskInsightsEndpoints
{
    public static IEndpointRouteBuilder MapTaskInsightsEndpoints(this IEndpointRouteBuilder app)
    {
        if (On(app, CommercialFeature.TaskPlanning))
        {
            app.MapGroup("/api/task-management/insights")
                .WithTags("Insights - planning")
                .RequireAuthorization()
                .RequireRateLimiting(NexusRateLimitPolicies.AuthenticatedApi)
                .MapGet("/dependency-graph", async (ITaskInsightsService s, CancellationToken ct) => (await s.GetDependencyGraphAsync(ct)).ToApiResult())
                .WithSummary("Every dependency link between tasks the caller may see (for the Gantt view)")
                .RequireAuthorization(TaskManagementPermissions.View);
        }

        if (On(app, CommercialFeature.ExecutiveDashboard))
        {
            app.MapGroup("/api/task-management/insights")
                .WithTags("Insights - dashboard")
                .RequireAuthorization()
                .RequireRateLimiting(NexusRateLimitPolicies.AuthenticatedApi)
                .MapGet("/overview", async (ITaskInsightsService s, CancellationToken ct) => (await s.GetOverviewAsync(ct)).ToApiResult())
                .WithSummary("On-time rate, overdue, review and SLA counts, weekly trend and the people with most overdue work")
                .RequireAuthorization(TaskManagementPermissions.View)
                .RequireAuthorization(CommercialPermissions.ViewDashboard);
        }

        if (On(app, CommercialFeature.AuditTrail))
        {
            app.MapGroup("/api/task-management/insights")
                .WithTags("Insights - audit trail")
                .RequireAuthorization()
                .RequireRateLimiting(NexusRateLimitPolicies.AuthenticatedApi)
                .MapGet("/changes", async (int? pageNumber, int? pageSize, string? search, Guid? userId, DateTimeOffset? from, DateTimeOffset? to, string? entity, string? sort, ITaskAuditFeed feed, CancellationToken ct) =>
                    (await feed.ListAsync(new AuditFeedQuery(
                        Math.Max(1, pageNumber ?? 1),
                        Math.Clamp(pageSize ?? 25, 1, 100),
                        search,
                        userId,
                        from,
                        to,
                        string.Equals(entity, "all", StringComparison.OrdinalIgnoreCase),
                        !string.Equals(sort, "asc", StringComparison.OrdinalIgnoreCase)), ct)).ToApiResult())
                .WithSummary("Who changed what on the tasks (the audit log), newest first")
                .RequireAuthorization(IdentityPermissions.AuditLogsView);
        }

        return app;
    }

    /// <summary>Strict gate: an unknown gate means off.</summary>
    private static bool On(IEndpointRouteBuilder app, string feature) =>
        app.ServiceProvider.GetService<IEditionFeatures>()?.IsEnabled(feature) ?? false;
}
