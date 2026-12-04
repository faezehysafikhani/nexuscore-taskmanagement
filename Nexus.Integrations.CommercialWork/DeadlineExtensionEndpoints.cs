using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Nexus.TaskManagement.Permissions;
using NexusCore.Application.Common;
using NexusCore.Application.Editions;
using NexusCore.Application.Security.RateLimiting;
using NexusCore.SharedKernel.Interfaces;

namespace Nexus.Integrations.CommercialWork;

public static class DeadlineExtensionEndpoints
{
    /// <summary>
    /// /api/deadline-extensions: a responsible person asks for a later due date, the task's creator approves or rejects it.
    /// Mapped only where the host turns DeadlineExtensions on (a host with no edition service maps nothing). Any task rule -
    /// who may see it, who may decide - is enforced by the service, not by the route.
    /// </summary>
    public static IEndpointRouteBuilder MapDeadlineExtensionEndpoints(this IEndpointRouteBuilder app)
    {
        if (!(app.ServiceProvider.GetService<IEditionFeatures>()?.IsEnabled(CommercialFeature.DeadlineExtensions) ?? false))
        {
            return app;
        }

        var group = app.MapGroup("/api/deadline-extensions").WithTags("Deadline extensions")
            .RequireAuthorization(TaskManagementPermissions.View)
            .RequireRateLimiting(NexusRateLimitPolicies.AuthenticatedApi);

        group.MapGet("", async (string? scope, bool? pendingOnly, ICurrentUserContext user, IDeadlineExtensionService s, CancellationToken ct) =>
            user is { TenantId: { } t, UserId: { } me } ? (await s.ListAsync(t, me, scope ?? "mine", pendingOnly ?? false, ct)).ToApiResult() : Results.Unauthorized());
        group.MapGet("by-task/{taskId:guid}", async (Guid taskId, ICurrentUserContext user, IDeadlineExtensionService s, CancellationToken ct) =>
            user is { TenantId: { } t, UserId: { } me } ? (await s.ForTaskAsync(t, me, taskId, ct)).ToApiResult() : Results.Unauthorized());
        group.MapPost("", async (CreateExtensionRequest body, ICurrentUserContext user, IDeadlineExtensionService s, CancellationToken ct) =>
            user is { TenantId: { } t, UserId: { } me } ? (await s.CreateAsync(t, me, body, ct)).ToApiResult() : Results.Unauthorized());
        group.MapPost("{id:guid}/approve", async (Guid id, DecideExtensionRequest body, ICurrentUserContext user, IDeadlineExtensionService s, CancellationToken ct) =>
            user is { TenantId: { } t, UserId: { } me } ? (await s.ApproveAsync(t, me, id, body, ct)).ToApiResult() : Results.Unauthorized());
        group.MapPost("{id:guid}/reject", async (Guid id, DecideExtensionRequest body, ICurrentUserContext user, IDeadlineExtensionService s, CancellationToken ct) =>
            user is { TenantId: { } t, UserId: { } me } ? (await s.RejectAsync(t, me, id, body, ct)).ToApiResult() : Results.Unauthorized());
        group.MapPost("{id:guid}/cancel", async (Guid id, ICurrentUserContext user, IDeadlineExtensionService s, CancellationToken ct) =>
            user is { TenantId: { } t, UserId: { } me } ? (await s.CancelAsync(t, me, id, ct)).ToApiResult() : Results.Unauthorized());
        return app;
    }
}
