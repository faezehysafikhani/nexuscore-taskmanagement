using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Nexus.Portfolio.Application;
using Nexus.Portfolio.Application.Dtos;
using Nexus.Portfolio.Permissions;
using NexusCore.Application.Common;
using NexusCore.SharedKernel.Interfaces;

namespace Nexus.Portfolio.Endpoints;

/// <summary>The management dashboard: one small endpoint per part of the page (cards, day panel, chart), each within what the caller may see.</summary>
public static class PortfolioDashboardEndpoints
{
    public static IEndpointRouteBuilder MapPortfolioDashboardEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/project-management/dashboard").WithTags("Dashboard").RequireAuthorization(PortfolioPermissions.View);

        // The cards and the chart in one request (the page asks this one): see IPortfolioDashboardService.GetOverviewAsync.
        group.MapGet("/overview", async (
                ICurrentUserContext currentUser, IAuthorizationService authorization, HttpContext httpContext,
                IPortfolioDashboardService service, CancellationToken cancellationToken) =>
            await QueryOf(currentUser, authorization, httpContext) is { } query
                ? (await service.GetOverviewAsync(query, cancellationToken)).ToApiResult()
                : Results.Unauthorized());

        group.MapGet("/summary", async (
                ICurrentUserContext currentUser, IAuthorizationService authorization, HttpContext httpContext,
                IPortfolioDashboardService service, CancellationToken cancellationToken) =>
            await QueryOf(currentUser, authorization, httpContext) is { } query
                ? (await service.GetSummaryAsync(query, cancellationToken)).ToApiResult()
                : Results.Unauthorized());

        group.MapGet("/charts", async (
                ICurrentUserContext currentUser, IAuthorizationService authorization, HttpContext httpContext,
                IPortfolioDashboardService service, CancellationToken cancellationToken) =>
            await QueryOf(currentUser, authorization, httpContext) is { } query
                ? (await service.GetChartsAsync(query, cancellationToken)).ToApiResult()
                : Results.Unauthorized());

        // `date` is the civil day as the client names it (yyyy-MM-dd); without it, today.
        group.MapGet("/daily-agenda", async (
                DateOnly? date, ICurrentUserContext currentUser, IAuthorizationService authorization, HttpContext httpContext,
                IPortfolioDashboardService service, CancellationToken cancellationToken) =>
            await QueryOf(currentUser, authorization, httpContext) is { } query
                ? (await service.GetDailyAgendaAsync(query, date ?? DateOnly.FromDateTime(DateTime.Now), cancellationToken)).ToApiResult()
                : Results.Unauthorized());

        return app;
    }

    private static async Task<PortfolioQuery?> QueryOf(ICurrentUserContext currentUser, IAuthorizationService authorization, HttpContext httpContext)
    {
        if (currentUser.TenantId is null || currentUser.UserId is null)
        {
            return null;
        }

        var viewAll = (await authorization.AuthorizeAsync(httpContext.User, PortfolioPermissions.ViewAll)).Succeeded;
        return new PortfolioQuery(currentUser.TenantId.Value, currentUser.UserId.Value, viewAll, null, null);
    }
}
