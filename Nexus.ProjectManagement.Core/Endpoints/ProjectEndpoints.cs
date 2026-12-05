using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Application.Dtos;
using Nexus.ProjectManagement.Core.Domain;
using Nexus.ProjectManagement.Core.Permissions;
using NexusCore.Application.Common;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.Core.Endpoints;

public static class ProjectEndpoints
{
    public static IEndpointRouteBuilder MapProjectEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/project-management/projects").WithTags("Projects").RequireAuthorization();

        group.MapGet("/", async (
                ICurrentUserContext currentUser, int? pageNumber, int? pageSize, string? search,
                ProjectType? type, ProjectStatus? status, Guid? organizationUnitId, Guid? managerUserId,
                ProjectSortBy? sortBy, bool? sortDescending,
                IProjectService service, CancellationToken cancellationToken) =>
            {
                if (currentUser.TenantId is null)
                {
                    return Results.Unauthorized();
                }

                var request = new ListProjectsRequest(
                    currentUser.TenantId.Value, Math.Max(1, pageNumber ?? 1), Math.Clamp(pageSize ?? 20, 1, 200), search, type, status,
                    organizationUnitId, managerUserId, sortBy ?? ProjectSortBy.CreatedAtUtc, sortDescending ?? true);
                return (await service.ListAsync(request, cancellationToken)).ToApiResult();
            })
            .RequireAuthorization(ProjectPermissions.View);

        // Planned / actual progress of several projects at once, read from whichever planning modules are installed.
        group.MapPost("/progress", async (ProjectProgressRequest request, ICurrentUserContext currentUser, IProjectProgressService service, CancellationToken cancellationToken) =>
            {
                if (currentUser.TenantId is null)
                {
                    return Results.Unauthorized();
                }

                return (await service.GetAsync(currentUser.TenantId.Value, request, cancellationToken)).ToApiResult();
            })
            .RequireAuthorization(ProjectPermissions.View);

        // «تصمیم ۴»: before a work calendar is changed, how many (approved) projects it would move.
        group.MapGet("/calendar-usage", async (Guid calendarId, ICurrentUserContext currentUser, IProjectService service, CancellationToken cancellationToken) =>
                currentUser.TenantId is { } tenantId
                    ? (await service.GetCalendarUsageAsync(tenantId, calendarId, cancellationToken)).ToApiResult()
                    : Results.Unauthorized())
            .RequireAuthorization(ProjectPermissions.View);

        group.MapGet("/{id:guid}", async (Guid id, IProjectService service, CancellationToken cancellationToken) =>
                (await service.GetAsync(id, cancellationToken)).ToApiResult())
            .RequireAuthorization(ProjectPermissions.View);

        // A dry run of create/update (add ?projectId= for an existing project): answers 204 if the project would be accepted, otherwise the same problem save would.
        group.MapPost("/check", async (CreateProjectRequest request, Guid? projectId, ICurrentUserContext currentUser, IProjectService service, CancellationToken cancellationToken) =>
                currentUser.TenantId is { } tenantId
                    ? (await service.CheckAsync(request with { TenantId = tenantId }, projectId, cancellationToken)).ToApiResult()
                    : Results.Unauthorized())
            .RequireAuthorization(ProjectPermissions.View);

        // M7: a project is created in the caller's own organization, whatever tenant the body names.
        group.MapPost("/", async (CreateProjectRequest request, ICurrentUserContext currentUser, IProjectService service, CancellationToken cancellationToken) =>
                currentUser.TenantId is { } tenantId
                    ? (await service.CreateAsync(request with { TenantId = tenantId }, cancellationToken)).ToApiResult()
                    : Results.Unauthorized())
            .RequireAuthorization(ProjectPermissions.Create);

        // Saving the charter and sending it for approval take the project's turn (IProjectCharterLock), so a save that was read before the
        // charter was sent cannot be written after it, and two sends cannot start two approvals.
        group.MapPut("/{id:guid}", async (Guid id, UpdateProjectRequest request, IProjectService service, IProjectCharterLock? charterLock, CancellationToken cancellationToken) =>
                await InTurnAsync(charterLock, id, async () => (await service.UpdateAsync(id, request, cancellationToken)).ToApiResult(), cancellationToken))
            .RequireAuthorization(ProjectPermissions.Edit);

        group.MapPost("/{id:guid}/archive", async (Guid id, IProjectService service, CancellationToken cancellationToken) =>
                (await service.ArchiveAsync(id, cancellationToken)).ToApiResult())
            .RequireAuthorization(ProjectPermissions.Delete);

        group.MapPut("/{id:guid}/status", async (Guid id, ChangeProjectStatusRequest request, IProjectService service, CancellationToken cancellationToken) =>
                (await service.ChangeStatusAsync(id, request, cancellationToken)).ToApiResult())
            .RequireAuthorization(ProjectPermissions.Edit);

        group.MapDelete("/{id:guid}", async (Guid id, IProjectService service, CancellationToken cancellationToken) =>
                (await service.DeleteAsync(id, cancellationToken)).ToApiResult())
            .RequireAuthorization(ProjectPermissions.Remove);

        group.MapPost("/{id:guid}/submit-for-approval", async (Guid id, IProjectService service, IProjectCharterLock? charterLock, CancellationToken cancellationToken) =>
                await InTurnAsync(charterLock, id, async () => (await service.SubmitForApprovalAsync(id, cancellationToken)).ToApiResult(), cancellationToken))
            .RequireAuthorization(ProjectPermissions.Submit);

        // Repairs a project whose approval state drifted from its approval (see IProjectService.SyncApprovalAsync).
        group.MapPost("/{id:guid}/approval/sync", async (Guid id, IProjectService service, CancellationToken cancellationToken) =>
                (await service.SyncApprovalAsync(id, cancellationToken)).ToApiResult())
            .RequireAuthorization(ProjectPermissions.View);

        // The number on the task centre's menu item: the signed-in user's new or overdue work items with nothing waiting for approval,
        // summed over the installed modules (one small call on page load instead of reading every project's plan in the browser).
        app.MapGet("/api/project-management/task-center/count", async (
                ICurrentUserContext currentUser, IEnumerable<ITaskCenterCountSource> sources, CancellationToken cancellationToken) =>
            {
                if (currentUser.TenantId is null || currentUser.UserId is null)
                {
                    return Results.Unauthorized();
                }

                var today = DateOnly.FromDateTime(DateTime.Now);
                var count = 0;
                foreach (var source in sources)
                {
                    count += await source.CountAsync(currentUser.TenantId.Value, currentUser.UserId.Value, today, cancellationToken);
                }

                return Result.Success(new TaskCenterCountDto(count)).ToApiResult();
            })
            .WithTags("Projects")
            .RequireAuthorization();

        return app;
    }

    /// <summary>Runs one change to a project's charter in that project's turn; without a lock installed it just runs.</summary>
    private static async Task<IResult> InTurnAsync(IProjectCharterLock? charterLock, Guid projectId, Func<Task<IResult>> work, CancellationToken cancellationToken)
    {
        if (charterLock is null)
        {
            return await work();
        }

        var turn = await charterLock.EnterAsync(projectId, cancellationToken);
        if (turn is null)
        {
            return Result.Failure(Error.Conflict("این پروژه هم‌اکنون توسط کاربر دیگری در حال تغییر یا ارسال است. چند لحظه بعد دوباره تلاش کنید.")).ToApiResult();
        }

        await using (turn)
        {
            return await work();
        }
    }
}
