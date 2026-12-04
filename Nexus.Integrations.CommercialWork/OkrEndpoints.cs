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

public static class OkrEndpoints
{
    /// <summary>
    /// /api/okr: objectives and key results. Reading needs Tasks.View, changing needs Tasks.Edit (and the service then requires the
    /// objective's owner or creator). Mapped only where the host turns Okr on; a host with no edition service maps nothing.
    /// </summary>
    public static IEndpointRouteBuilder MapOkrEndpoints(this IEndpointRouteBuilder app)
    {
        if (!(app.ServiceProvider.GetService<IEditionFeatures>()?.IsEnabled(CommercialFeature.Okr) ?? false))
        {
            return app;
        }

        var read = app.MapGroup("/api/okr").WithTags("OKR").RequireRateLimiting(NexusRateLimitPolicies.AuthenticatedApi).RequireAuthorization(TaskManagementPermissions.View);
        var write = app.MapGroup("/api/okr").WithTags("OKR").RequireRateLimiting(NexusRateLimitPolicies.AuthenticatedApi).RequireAuthorization(TaskManagementPermissions.Edit);

        read.MapGet("objectives", async (string? status, bool? mine, ICurrentUserContext u, IOkrService s, CancellationToken ct) =>
            u is { TenantId: { } t, UserId: { } me } ? (await s.ListAsync(t, me, status ?? "active", mine ?? false, ct)).ToApiResult() : Results.Unauthorized());
        read.MapGet("key-results/{id:guid}/check-ins", async (Guid id, ICurrentUserContext u, IOkrService s, CancellationToken ct) =>
            u is { TenantId: { } t } ? (await s.CheckInsAsync(t, id, ct)).ToApiResult() : Results.Unauthorized());

        write.MapPost("objectives", async (SaveObjectiveRequest b, ICurrentUserContext u, IOkrService s, CancellationToken ct) =>
            u is { TenantId: { } t, UserId: { } me } ? (await s.CreateObjectiveAsync(t, me, b, ct)).ToApiResult() : Results.Unauthorized());
        write.MapPut("objectives/{id:guid}", async (Guid id, SaveObjectiveRequest b, ICurrentUserContext u, IOkrService s, CancellationToken ct) =>
            u is { TenantId: { } t, UserId: { } me } ? (await s.UpdateObjectiveAsync(t, me, id, b, ct)).ToApiResult() : Results.Unauthorized());
        write.MapPost("objectives/{id:guid}/close", async (Guid id, ICurrentUserContext u, IOkrService s, CancellationToken ct) =>
            u is { TenantId: { } t, UserId: { } me } ? (await s.SetClosedAsync(t, me, id, true, ct)).ToApiResult() : Results.Unauthorized());
        write.MapPost("objectives/{id:guid}/reopen", async (Guid id, ICurrentUserContext u, IOkrService s, CancellationToken ct) =>
            u is { TenantId: { } t, UserId: { } me } ? (await s.SetClosedAsync(t, me, id, false, ct)).ToApiResult() : Results.Unauthorized());
        write.MapDelete("objectives/{id:guid}", async (Guid id, ICurrentUserContext u, IOkrService s, CancellationToken ct) =>
            u is { TenantId: { } t, UserId: { } me } ? (await s.DeleteObjectiveAsync(t, me, id, ct)).ToApiResult() : Results.Unauthorized());
        write.MapPost("objectives/{id:guid}/key-results", async (Guid id, SaveKeyResultRequest b, ICurrentUserContext u, IOkrService s, CancellationToken ct) =>
            u is { TenantId: { } t, UserId: { } me } ? (await s.AddKeyResultAsync(t, me, id, b, ct)).ToApiResult() : Results.Unauthorized());
        write.MapPut("key-results/{id:guid}", async (Guid id, SaveKeyResultRequest b, ICurrentUserContext u, IOkrService s, CancellationToken ct) =>
            u is { TenantId: { } t, UserId: { } me } ? (await s.UpdateKeyResultAsync(t, me, id, b, ct)).ToApiResult() : Results.Unauthorized());
        write.MapDelete("key-results/{id:guid}", async (Guid id, ICurrentUserContext u, IOkrService s, CancellationToken ct) =>
            u is { TenantId: { } t, UserId: { } me } ? (await s.DeleteKeyResultAsync(t, me, id, ct)).ToApiResult() : Results.Unauthorized());
        write.MapPost("key-results/{id:guid}/check-in", async (Guid id, CheckInRequest b, ICurrentUserContext u, IOkrService s, CancellationToken ct) =>
            u is { TenantId: { } t, UserId: { } me } ? (await s.CheckInAsync(t, me, id, b, ct)).ToApiResult() : Results.Unauthorized());
        write.MapPut("key-results/{id:guid}/tasks", async (Guid id, LinkTasksRequest b, ICurrentUserContext u, IOkrService s, CancellationToken ct) =>
            u is { TenantId: { } t, UserId: { } me } ? (await s.LinkTasksAsync(t, me, id, b, ct)).ToApiResult() : Results.Unauthorized());
        return app;
    }
}
