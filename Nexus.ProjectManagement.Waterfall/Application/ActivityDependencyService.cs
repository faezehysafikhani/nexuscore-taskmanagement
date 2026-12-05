using Nexus.ProjectManagement.Core.Application;
using NexusCore.Application.Identity.Permissions;
using Nexus.ProjectManagement.Waterfall.Permissions;
using Nexus.ProjectManagement.Waterfall.Application.Dtos;
using Nexus.ProjectManagement.Waterfall.Application.Scheduling;
using Nexus.ProjectManagement.Waterfall.Domain;
using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.Waterfall.Application;

public sealed class ActivityDependencyService(
    IActivityDependencyRepository repository,
    IActivityRepository activityRepository,
    IWaterfallUnitOfWork unitOfWork,
    IScopedPermissionAuthorizer? permissions = null,
    IProjectReadinessGate? readiness = null,
    IScheduleLockGuard? lockGuard = null) : IActivityDependencyService
{
    private async Task<Error?> LockedAsync(Guid projectId, CancellationToken cancellationToken) =>
        lockGuard is null ? null : await lockGuard.CheckAsync(projectId, cancellationToken);

    public async Task<Result<IReadOnlyList<ActivityDependencyDto>>> ListByProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (await permissions.RequireAsync(PermissionScope.Project, projectId, WaterfallPermissions.View, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<IReadOnlyList<ActivityDependencyDto>>(notAllowed);
        }

        var dependencies = await repository.ListByProjectAsync(projectId, cancellationToken);
        return Result.Success<IReadOnlyList<ActivityDependencyDto>>(dependencies.Select(ToDto).ToList());
    }

    public async Task<Result<ActivityDependencyDto>> CreateAsync(CreateActivityDependencyRequest request, CancellationToken cancellationToken)
    {
        if (await permissions.RequireAsync(PermissionScope.Project, request.ProjectId, WaterfallPermissions.ManageSchedule, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<ActivityDependencyDto>(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(request.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure<ActivityDependencyDto>(locked);
        }

        if (await LockedAsync(request.ProjectId, cancellationToken) is { } createLocked)
        {
            return Result.Failure<ActivityDependencyDto>(createLocked);
        }

        if (request.PredecessorActivityId == request.SuccessorActivityId)
        {
            return Result.Failure<ActivityDependencyDto>(Error.Validation("An activity cannot depend on itself."));
        }

        var activities = await activityRepository.ListByProjectAsync(request.ProjectId, cancellationToken);
        var predecessor = activities.SingleOrDefault(a => a.Id == request.PredecessorActivityId);
        var successor = activities.SingleOrDefault(a => a.Id == request.SuccessorActivityId);
        if (predecessor is null || successor is null)
        {
            return Result.Failure<ActivityDependencyDto>(Error.NotFound("Both activities must exist in the project."));
        }

        // A summary activity's dates are the span of its children, so a link to it would have to
        // push every child; links connect the leaf activities that actually carry the work.
        if (activities.Any(a => a.ParentActivityId == predecessor.Id) || activities.Any(a => a.ParentActivityId == successor.Id))
        {
            return Result.Failure<ActivityDependencyDto>(Error.Validation("Dependencies connect activities without sub-activities."));
        }

        var existing = await repository.ListByProjectAsync(request.ProjectId, cancellationToken);
        if (existing.Any(d => d.PredecessorActivityId == predecessor.Id && d.SuccessorActivityId == successor.Id))
        {
            return Result.Failure<ActivityDependencyDto>(Error.Conflict("These activities are already linked."));
        }

        if (DependencyGraph.WouldCreateCycle(
                existing.Select(d => (d.PredecessorActivityId, d.SuccessorActivityId)), predecessor.Id, successor.Id))
        {
            return Result.Failure<ActivityDependencyDto>(Error.Conflict("This link would create a circular dependency."));
        }

        var dependency = new ActivityDependency(
            Guid.NewGuid(), request.TenantId, request.ProjectId, predecessor.Id, successor.Id, request.Type, request.LagDays);
        await repository.AddAsync(dependency, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(ToDto(dependency));
    }

    public async Task<Result<ActivityDependencyDto>> UpdateAsync(Guid id, UpdateActivityDependencyRequest request, CancellationToken cancellationToken)
    {
        var dependency = await repository.GetByIdAsync(id, cancellationToken);
        if (dependency is null)
        {
            return Result.Failure<ActivityDependencyDto>(Error.NotFound("Dependency not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, dependency.ProjectId, WaterfallPermissions.ManageSchedule, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<ActivityDependencyDto>(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(dependency.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure<ActivityDependencyDto>(locked);
        }

        if (await LockedAsync(dependency.ProjectId, cancellationToken) is { } updateLocked)
        {
            return Result.Failure<ActivityDependencyDto>(updateLocked);
        }

        dependency.Update(request.Type, request.LagDays);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(ToDto(dependency));
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var dependency = await repository.GetByIdAsync(id, cancellationToken);
        if (dependency is null)
        {
            return Result.Failure(Error.NotFound("Dependency not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, dependency.ProjectId, WaterfallPermissions.ManageSchedule, cancellationToken) is { } notAllowed)
        {
            return Result.Failure(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(dependency.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure(locked);
        }

        if (await LockedAsync(dependency.ProjectId, cancellationToken) is { } deleteLocked)
        {
            return Result.Failure(deleteLocked);
        }

        await repository.RemoveAsync(dependency, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<IReadOnlyList<ActivityDependencyDto>>> SetPredecessorAsync(SetActivityPredecessorRequest request, CancellationToken cancellationToken)
    {
        if (await permissions.RequireAsync(PermissionScope.Project, request.ProjectId, WaterfallPermissions.ManageSchedule, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<IReadOnlyList<ActivityDependencyDto>>(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(request.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure<IReadOnlyList<ActivityDependencyDto>>(locked);
        }

        if (await LockedAsync(request.ProjectId, cancellationToken) is { } predecessorLocked)
        {
            return Result.Failure<IReadOnlyList<ActivityDependencyDto>>(predecessorLocked);
        }

        var activities = await activityRepository.ListByProjectAsync(request.ProjectId, cancellationToken);
        var successor = activities.SingleOrDefault(a => a.Id == request.SuccessorActivityId);
        if (successor is null)
        {
            return Result.Failure<IReadOnlyList<ActivityDependencyDto>>(Error.NotFound("The activity must exist in the project."));
        }

        var existing = await repository.ListByProjectAsync(request.ProjectId, cancellationToken);
        var incoming = existing.Where(d => d.SuccessorActivityId == successor.Id).ToList();

        if (request.PredecessorActivityId is not { } predecessorId)
        {
            await repository.RemoveRangeAsync(incoming, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Success<IReadOnlyList<ActivityDependencyDto>>([]);
        }

        var predecessor = activities.SingleOrDefault(a => a.Id == predecessorId);
        if (predecessor is null)
        {
            return Result.Failure<IReadOnlyList<ActivityDependencyDto>>(Error.NotFound("Both activities must exist in the project."));
        }

        if (predecessor.Id == successor.Id)
        {
            return Result.Failure<IReadOnlyList<ActivityDependencyDto>>(Error.Validation("An activity cannot depend on itself."));
        }

        if (activities.Any(a => a.ParentActivityId == predecessor.Id) || activities.Any(a => a.ParentActivityId == successor.Id))
        {
            return Result.Failure<IReadOnlyList<ActivityDependencyDto>>(Error.Validation("Dependencies connect activities without sub-activities."));
        }

        var remaining = existing.Except(incoming).Select(d => (d.PredecessorActivityId, d.SuccessorActivityId));
        if (DependencyGraph.WouldCreateCycle(remaining, predecessor.Id, successor.Id))
        {
            return Result.Failure<IReadOnlyList<ActivityDependencyDto>>(Error.Conflict("This link would create a circular dependency."));
        }

        var kept = incoming.FirstOrDefault(d => d.PredecessorActivityId == predecessor.Id);
        ActivityDependency link;
        if (kept is not null)
        {
            kept.Update(request.Type, request.LagDays);
            link = kept;
            await repository.RemoveRangeAsync(incoming.Where(d => d != kept).ToList(), cancellationToken);
        }
        else
        {
            await repository.RemoveRangeAsync(incoming, cancellationToken);
            link = new ActivityDependency(Guid.NewGuid(), request.TenantId, request.ProjectId, predecessor.Id, successor.Id, request.Type, request.LagDays);
            await repository.AddAsync(link, cancellationToken);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success<IReadOnlyList<ActivityDependencyDto>>([ToDto(link)]);
    }

    private static ActivityDependencyDto ToDto(ActivityDependency dependency) => new(
        dependency.Id, dependency.TenantId, dependency.ProjectId, dependency.PredecessorActivityId,
        dependency.SuccessorActivityId, dependency.Type, dependency.LagDays);
}
