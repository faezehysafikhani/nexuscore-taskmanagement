using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Waterfall.Application;
using Nexus.ProjectManagement.Waterfall.Application.Dtos;
using Nexus.ProjectManagement.Waterfall.Permissions;
using NexusCore.Application.Common;
using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.Waterfall.Endpoints;

public static class ScheduleChangeEndpoints
{
    /// <summary>Mapped by <see cref="ActivityEndpoints.MapWaterfallEndpoints"/> with the other schedule routes.</summary>
    public static IEndpointRouteBuilder MapScheduleChangeEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/project-management/waterfall/schedule").WithTags("Waterfall Schedule").RequireAuthorization();

        // Saving the schedule takes the project's turn (the same one the charter's save and send take), so two saves - a double click, two
        // people - cannot each read the schedule before the other's and start two proposals. The permission checks are in the service,
        // because what the change set contains decides which of the project's permissions it needs.
        group.MapPost("/changes", async (
                SaveScheduleChangesRequest request, IScheduleChangeService service, [FromServices] IProjectCharterLock? projectLock, CancellationToken cancellationToken) =>
            {
                if (projectLock is null)
                {
                    return (await service.SaveAsync(request, cancellationToken)).ToApiResult();
                }

                var turn = await projectLock.EnterAsync(request.ProjectId, cancellationToken);
                if (turn is null)
                {
                    return Result.Failure(Error.Conflict("این پروژه هم‌اکنون توسط کاربر دیگری در حال تغییر یا ارسال است. چند لحظه بعد دوباره تلاش کنید.")).ToApiResult();
                }

                await using (turn)
                {
                    return (await service.SaveAsync(request, cancellationToken)).ToApiResult();
                }
            })
            .RequireAuthorization(WaterfallPermissions.Edit);

        // Many proposals' summaries in one call (the approval centre names each by its project and counts).
        group.MapPost("/revisions/summaries", async (ScheduleRevisionBriefsRequest request, IScheduleChangeService service, CancellationToken cancellationToken) =>
                (await service.GetRevisionBriefsAsync(request.Ids ?? [], cancellationToken)).ToApiResult())
            .RequireAuthorization(WaterfallPermissions.View);

        group.MapGet("/revisions/{id:guid}", async (Guid id, IScheduleChangeService service, CancellationToken cancellationToken) =>
                (await service.GetRevisionAsync(id, cancellationToken)).ToApiResult())
            .RequireAuthorization(WaterfallPermissions.View);

        return app;
    }
}
