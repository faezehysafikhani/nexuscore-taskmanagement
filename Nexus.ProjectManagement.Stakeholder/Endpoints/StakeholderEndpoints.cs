using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Nexus.ProjectManagement.StakeholderManagement.Application;
using Nexus.ProjectManagement.StakeholderManagement.Application.Dtos;
using Nexus.ProjectManagement.StakeholderManagement.Permissions;
using NexusCore.Application.Common;
using NexusCore.Application.Identity.Permissions;
using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.StakeholderManagement.Endpoints;

public static class StakeholderEndpoints
{
    public static IEndpointRouteBuilder MapStakeholderEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/project-management/stakeholders").WithTags("Stakeholders").RequireAuthorization();

        group.MapGet("/", async (Guid projectId, IStakeholderService service, CancellationToken cancellationToken) =>
                (await service.ListByProjectAsync(projectId, cancellationToken)).ToApiResult())
            .RequireAuthorization(StakeholderPermissions.View);

        group.MapPost("/for-projects", async (ListStakeholdersForProjectsRequest request, IStakeholderService service, CancellationToken cancellationToken) =>
                (await service.ListForProjectsAsync(request, cancellationToken)).ToApiResult())
            .RequireAuthorization(StakeholderPermissions.View);

        group.MapGet("/settings", async (Guid projectId, IStakeholderService service, CancellationToken cancellationToken) =>
                (await service.GetSettingsAsync(projectId, cancellationToken)).ToApiResult())
            .RequireAuthorization(StakeholderPermissions.View);

        group.MapPost("/settings/for-projects", async (StakeholderSettingsForProjectsRequest request, IStakeholderService service, CancellationToken cancellationToken) =>
                (await service.GetSettingsForProjectsAsync(request, cancellationToken)).ToApiResult())
            .RequireAuthorization(StakeholderPermissions.View);

        group.MapPut("/settings", async (SaveStakeholderSettingsRequest request, IStakeholderService service, CancellationToken cancellationToken) =>
                (await service.SaveSettingsAsync(request, cancellationToken)).ToApiResult())
            .RequireAuthorization(StakeholderPermissions.Edit);

        group.MapGet("/matrix", async (Guid projectId, IStakeholderService service, CancellationToken cancellationToken) =>
                (await service.GetMatrixAsync(projectId, cancellationToken)).ToApiResult())
            .RequireAuthorization(StakeholderPermissions.View);

        group.MapGet("/{id:guid}", async (Guid id, IStakeholderService service, CancellationToken cancellationToken) =>
                (await service.GetAsync(id, cancellationToken)).ToApiResult())
            .RequireAuthorization(StakeholderPermissions.View);

        group.MapPost("/", async (CreateStakeholderRequest request, IStakeholderService service, CancellationToken cancellationToken) =>
                (await service.CreateAsync(request, cancellationToken)).ToApiResult())
            .RequireAuthorization(StakeholderPermissions.Create);

        group.MapPut("/{id:guid}", async (Guid id, UpdateStakeholderRequest request, IStakeholderService service, CancellationToken cancellationToken) =>
                (await service.UpdateAsync(id, request, cancellationToken)).ToApiResult())
            .RequireAuthorization(StakeholderPermissions.Edit);

        group.MapDelete("/{id:guid}", async (Guid id, IStakeholderService service, CancellationToken cancellationToken) =>
                (await service.DeleteAsync(id, cancellationToken)).ToApiResult())
            .RequireAuthorization(StakeholderPermissions.Delete);

        group.MapPost("/{id:guid}/submit-for-approval", async (Guid id, IStakeholderService service, CancellationToken cancellationToken) =>
                (await service.SubmitForApprovalAsync(id, cancellationToken)).ToApiResult())
            .RequireAuthorization(StakeholderPermissions.Submit);

        group.MapPost("/analyze", async (Guid projectId, string projectContext, [FromServices] IStakeholderAnalyzer? analyzer, [FromServices] IScopedPermissionAuthorizer? permissions, CancellationToken cancellationToken) =>
            {
                // This route has no service of its own, so the per-project permission is asked here.
                if (await permissions.RequireAsync(PermissionScope.Project, projectId, StakeholderPermissions.Create, cancellationToken) is { } notAllowed)
                {
                    return Result.Failure(notAllowed).ToApiResult();
                }

                if (analyzer is null)
                {
                    return Results.Problem("AI stakeholder analysis is not configured for this deployment.", statusCode: StatusCodes.Status501NotImplemented);
                }

                var suggestions = await analyzer.AnalyzeAsync(projectId, projectContext, cancellationToken);
                return Results.Ok(suggestions);
            })
            .RequireAuthorization(StakeholderPermissions.Create);

        return app;
    }
}
