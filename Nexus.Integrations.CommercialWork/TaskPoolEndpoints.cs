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

public static class TaskPoolEndpoints
{
    /// <summary>
    /// /api/task-pool: the creator puts up a task nobody is responsible for, anyone takes it. Posting and taking need
    /// Tasks.Edit (taking makes the person responsible), listing needs Tasks.View. Mapped only where the host turns TaskPool on.
    /// </summary>
    public static IEndpointRouteBuilder MapTaskPoolEndpoints(this IEndpointRouteBuilder app)
    {
        if (!(app.ServiceProvider.GetService<IEditionFeatures>()?.IsEnabled(CommercialFeature.TaskPool) ?? false))
        {
            return app;
        }

        var group = app.MapGroup("/api/task-pool").WithTags("Task pool").RequireRateLimiting(NexusRateLimitPolicies.AuthenticatedApi);

        group.MapGet("", async (string? scope, ICurrentUserContext user, ITaskPoolService s, CancellationToken ct) =>
            user is { TenantId: { } t, UserId: { } me } ? (await s.ListAsync(t, me, scope ?? "open", ct)).ToApiResult() : Results.Unauthorized())
            .RequireAuthorization(TaskManagementPermissions.View);
        group.MapPost("", async (PostToPoolRequest body, ICurrentUserContext user, ITaskPoolService s, CancellationToken ct) =>
            user is { TenantId: { } t, UserId: { } me } ? (await s.PostAsync(t, me, body.TaskId, ct)).ToApiResult() : Results.Unauthorized())
            .RequireAuthorization(TaskManagementPermissions.Edit);
        group.MapPost("new", async (CreatePoolTaskRequest body, ICurrentUserContext user, ITaskPoolService s, CancellationToken ct) =>
            user is { TenantId: { } t, UserId: { } me } ? (await s.CreateAsync(t, me, body, ct)).ToApiResult() : Results.Unauthorized())
            .RequireAuthorization(TaskManagementPermissions.Create);
        group.MapPost("{taskId:guid}/claim", async (Guid taskId, ICurrentUserContext user, ITaskPoolService s, CancellationToken ct) =>
            user is { TenantId: { } t, UserId: { } me } ? (await s.ClaimAsync(t, me, taskId, ct)).ToApiResult() : Results.Unauthorized())
            .RequireAuthorization(TaskManagementPermissions.Edit);
        group.MapPost("{taskId:guid}/release", async (Guid taskId, ICurrentUserContext user, ITaskPoolService s, CancellationToken ct) =>
            user is { TenantId: { } t, UserId: { } me } ? (await s.ReleaseAsync(t, me, taskId, ct)).ToApiResult() : Results.Unauthorized())
            .RequireAuthorization(TaskManagementPermissions.Edit);
        group.MapDelete("{taskId:guid}", async (Guid taskId, ICurrentUserContext user, ITaskPoolService s, CancellationToken ct) =>
            user is { TenantId: { } t, UserId: { } me } ? (await s.WithdrawAsync(t, me, taskId, ct)).ToApiResult() : Results.Unauthorized())
            .RequireAuthorization(TaskManagementPermissions.Edit);
        return app;
    }
}
