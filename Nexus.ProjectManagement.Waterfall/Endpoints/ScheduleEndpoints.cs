using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Nexus.ProjectManagement.Waterfall.Application;
using Nexus.ProjectManagement.Waterfall.Application.Dtos;
using Nexus.ProjectManagement.Waterfall.Permissions;
using NexusCore.Application.Common;
using NexusCore.SharedKernel.Results;
using NexusCore.Application.Identity.Permissions;

namespace Nexus.ProjectManagement.Waterfall.Endpoints;

public static class ScheduleEndpoints
{
    /// <summary>Mapped by <see cref="ActivityEndpoints.MapWaterfallEndpoints"/>, so a host that
    /// already maps Waterfall picks these up without a new call.</summary>
    public static IEndpointRouteBuilder MapScheduleEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/project-management/waterfall/schedule").WithTags("Waterfall Schedule").RequireAuthorization();

        // The schedule service is also a calculation other modules use (the portfolio's progress, MS Project, baselines), so it does not ask
        // the project's roles itself: its routes ask here.
        group.MapGet("/", async (Guid projectId, IScheduleService service, [FromServices] IScopedPermissionAuthorizer? permissions, CancellationToken cancellationToken) =>
                await permissions.RequireAsync(PermissionScope.Project, projectId, WaterfallPermissions.View, cancellationToken) is { } notAllowed
                    ? Result.Failure(notAllowed).ToApiResult()
                    : (await service.GetScheduleAsync(projectId, cancellationToken)).ToApiResult())
            .RequireAuthorization(WaterfallPermissions.View);

        group.MapGet("/plan", async (Guid projectId, IScheduleService service, [FromServices] IScopedPermissionAuthorizer? permissions, CancellationToken cancellationToken) =>
                await permissions.RequireAsync(PermissionScope.Project, projectId, WaterfallPermissions.View, cancellationToken) is { } notAllowed
                    ? Result.Failure(notAllowed).ToApiResult()
                    : (await service.GetPlanAsync(projectId, forEditing: true, cancellationToken)).ToApiResult())
            .RequireAuthorization(WaterfallPermissions.View);

        group.MapPost("/plans", async (ProjectPlansForProjectsRequest request, IScheduleService service, [FromServices] IScopedPermissionAuthorizer? permissions, CancellationToken cancellationToken) =>
            {
                // Only the projects whose plan the person may see; the others are left out rather than failing the list.
                var visible = await permissions.FilterAsync(PermissionScope.Project, request.ProjectIds, WaterfallPermissions.View, cancellationToken);
                return (await service.GetPlansAsync(visible, cancellationToken)).ToApiResult();
            })
            .RequireAuthorization(WaterfallPermissions.View);

        group.MapPost("/apply", async (Guid projectId, IScheduleService service, [FromServices] IScopedPermissionAuthorizer? permissions, CancellationToken cancellationToken) =>
                await permissions.RequireAsync(PermissionScope.Project, projectId, WaterfallPermissions.ManageSchedule, cancellationToken) is { } notAllowed
                    ? Result.Failure(notAllowed).ToApiResult()
                    : (await service.ApplyScheduleAsync(projectId, cancellationToken)).ToApiResult())
            .RequireAuthorization(WaterfallPermissions.ManageSchedule);

        return app;
    }
}
