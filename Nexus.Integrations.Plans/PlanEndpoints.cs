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
    /// /api/plans. An organization (anyone signed in sees; Membership.Manage changes): the plans on sale, its own plan, its own
    /// trial and its orders. The seller (Plans.Manage, a permission only we hold): the catalogue, every organization's orders and
    /// giving an organization a plan. Mapped only where the host turns Plans on.
    /// </summary>
    public static IEndpointRouteBuilder MapPlanEndpoints(this IEndpointRouteBuilder app)
    {
        if (!(app.ServiceProvider.GetService<IEditionFeatures>()?.IsEnabled(CommercialFeature.Plans) ?? false))
        {
            return app;
        }

        // Before signing in: what the plans are (no organization data). Rate limited like the sign-in routes.
        app.MapGet("/api/plans/public", async (IPlanService s, CancellationToken ct) => Results.Ok(await s.PublicAsync(ct)))
            .WithTags("Plans").AllowAnonymous().RequireRateLimiting(NexusRateLimitPolicies.Auth);

        app.MapPost("/api/plans/public/leads", async (CreateLeadRequest body, IPlanService s, CancellationToken ct) => (await s.CreateLeadAsync(body, ct)).ToApiResult())
            .WithTags("Plans").AllowAnonymous().RequireRateLimiting(NexusRateLimitPolicies.Auth);

        var group = app.MapGroup("/api/plans").WithTags("Plans").RequireAuthorization()
            .RequireRateLimiting(NexusRateLimitPolicies.AuthenticatedApi);

        group.MapGet("catalog", async (IPlanService s, CancellationToken ct) => Results.Ok(await s.ListAsync(false, ct)));
        group.MapGet("subscription", async (ICurrentUserContext user, IPlanService s, CancellationToken ct) =>
            user.TenantId is { } t ? Results.Ok(await s.GetSubscriptionAsync(t, ct)) : Results.Unauthorized());
        group.MapPost("subscription/trial", async (ICurrentUserContext user, IPlanService s, CancellationToken ct) =>
                user.TenantId is { } t ? (await s.StartTrialAsync(t, ct)).ToApiResult() : Results.Unauthorized())
            .RequireAuthorization(TaskManagementPermissions.ManageMembership);

        var orders = group.MapGroup("orders");
        orders.MapGet("", async (ICurrentUserContext user, IPlanService s, CancellationToken ct) =>
            user.TenantId is { } t ? Results.Ok(await s.ListMyOrdersAsync(t, ct)) : Results.Unauthorized());
        orders.MapPost("", async (CreateOrderRequest body, ICurrentUserContext user, IPlanService s, CancellationToken ct) =>
                user is { TenantId: { } t, UserId: { } me } ? (await s.CreateOrderAsync(t, me, body, ct)).ToApiResult() : Results.Unauthorized())
            .RequireAuthorization(TaskManagementPermissions.ManageMembership);
        orders.MapPost("{id:guid}/cancel", async (Guid id, ICurrentUserContext user, IPlanService s, CancellationToken ct) =>
                user is { TenantId: { } t, UserId: { } me } ? (await s.CancelOrderAsync(t, me, id, ct)).ToApiResult() : Results.Unauthorized())
            .RequireAuthorization(TaskManagementPermissions.ManageMembership);

        orders.MapGet("quote", async (string planCode, int months, ICurrentUserContext user, IPlanService s, CancellationToken ct) =>
            user.TenantId is { } t ? (await s.QuoteAsync(t, planCode, months, ct)).ToApiResult() : Results.Unauthorized());
        orders.MapPost("{id:guid}/pay", async (Guid id, ICurrentUserContext user, IPlanService s, CancellationToken ct) =>
                user is { TenantId: { } t, UserId: { } me } ? (await s.StartPaymentAsync(t, me, id, ct)).ToApiResult() : Results.Unauthorized())
            .RequireAuthorization(TaskManagementPermissions.ManageMembership);
        group.MapGet("gateway", (IPlanService s) => Results.Ok(new { sandbox = s.SandboxEnabled }));
        group.MapPost("payments/{id:guid}/sandbox", async (Guid id, SandboxResultRequest body, ICurrentUserContext user, IPlanService s, CancellationToken ct) =>
                user.TenantId is { } t ? (await s.CompleteSandboxPaymentAsync(t, id, body.Success, ct)).ToApiResult() : Results.Unauthorized())
            .RequireAuthorization(TaskManagementPermissions.ManageMembership);
        group.MapGet("invoices", async (ICurrentUserContext user, IPlanService s, CancellationToken ct) =>
            user.TenantId is { } t ? Results.Ok(await s.ListInvoicesAsync(t, ct)) : Results.Unauthorized());

        var seller = group.MapGroup("admin").RequireAuthorization(CommercialPermissions.ManagePlans);
        seller.MapGet("plans", async (IPlanService s, CancellationToken ct) => Results.Ok(await s.ListAsync(true, ct)));
        seller.MapPost("plans", async (SavePlanRequest body, IPlanService s, CancellationToken ct) => (await s.SaveAsync(null, body, ct)).ToApiResult());
        seller.MapPut("plans/{id:guid}", async (Guid id, SavePlanRequest body, IPlanService s, CancellationToken ct) => (await s.SaveAsync(id, body, ct)).ToApiResult());
        seller.MapGet("orders", async (OrderStatus? status, IPlanService s, CancellationToken ct) => Results.Ok(await s.ListAllOrdersAsync(status, ct)));
        seller.MapGet("leads", async (IPlanService s, CancellationToken ct) => Results.Ok(await s.ListLeadsAsync(ct)));
        seller.MapPost("leads/{id:guid}/handled", async (Guid id, IPlanService s, CancellationToken ct) => (await s.SetLeadHandledAsync(id, true, ct)).ToApiResult());
        seller.MapGet("invoices", async (IPlanService s, CancellationToken ct) => Results.Ok(await s.ListInvoicesAsync(null, ct)));
        seller.MapPost("orders/{id:guid}/approve", async (Guid id, DecideOrderRequest body, ICurrentUserContext user, IPlanService s, CancellationToken ct) =>
            user.UserId is { } me ? (await s.ApproveOrderAsync(me, id, body, ct)).ToApiResult() : Results.Unauthorized());
        seller.MapPost("orders/{id:guid}/reject", async (Guid id, DecideOrderRequest body, ICurrentUserContext user, IPlanService s, CancellationToken ct) =>
            user.UserId is { } me ? (await s.RejectOrderAsync(me, id, body, ct)).ToApiResult() : Results.Unauthorized());
        seller.MapPut("tenants/{tenantId:guid}/subscription", async (Guid tenantId, AssignPlanRequest body, IPlanService s, CancellationToken ct) =>
            (await s.AssignAsync(tenantId, body, ct)).ToApiResult());
        return app;
    }
}
