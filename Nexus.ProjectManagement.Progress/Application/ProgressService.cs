using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Progress.Application.Dtos;
using Nexus.ProjectManagement.Progress.Domain;
using Nexus.ProjectManagement.Progress.Permissions;
using NexusCore.Application.Approvals;
using NexusCore.Application.Identity.Permissions;
using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.Progress.Application;

/// <summary>Fully usable without the optional summary integration and without Workflow, using the
/// same optional-approval pattern as Risk/Stakeholder.</summary>
public sealed class ProgressService(
    IProgressRepository repository,
    IProgressUnitOfWork unitOfWork,
    IApprovalRequester approvalRequester,
    IProjectOwnershipAuthorizer? ownership = null,
    IScopedPermissionAuthorizer? permissions = null,
    IProjectReadinessGate? readiness = null) : IProgressService
{
    public async Task<Result<IReadOnlyList<ProgressUpdateDto>>> ListForProjectsAsync(ListProgressUpdatesForProjectsRequest request, CancellationToken cancellationToken)
    {
        // Only the projects whose progress reports the person may see; the others are left out rather than failing the list.
        var ids = (await permissions.FilterAsync(PermissionScope.Project, request.ProjectIds.Distinct(), ProgressPermissions.View, cancellationToken)).ToList();
        if (ids.Count == 0)
        {
            return Result.Success<IReadOnlyList<ProgressUpdateDto>>([]);
        }

        var items = await ownership.VisibleAsync(await repository.ListByProjectsAsync(ids, cancellationToken), x => x.ProjectId, x => x.ApprovalStatus == ApprovalStatus.NotSubmitted, x => x.CreatedByUserId, cancellationToken);
        return Result.Success<IReadOnlyList<ProgressUpdateDto>>(items.Select(ToDto).ToList());
    }

    public async Task<Result<IReadOnlyList<ProgressUpdateDto>>> ListByProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (await permissions.RequireAsync(PermissionScope.Project, projectId, ProgressPermissions.View, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<IReadOnlyList<ProgressUpdateDto>>(notAllowed);
        }

        var updates = await ownership.VisibleAsync(await repository.ListByProjectAsync(projectId, cancellationToken), x => x.ProjectId, x => x.ApprovalStatus == ApprovalStatus.NotSubmitted, x => x.CreatedByUserId, cancellationToken);
        return Result.Success<IReadOnlyList<ProgressUpdateDto>>(updates.Select(ToDto).ToList());
    }

    public async Task<Result<ProgressUpdateDto>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var update = await repository.GetByIdAsync(id, cancellationToken);
        if (update is null)
        {
            return Result.Failure<ProgressUpdateDto>(Error.NotFound("Progress update not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, update.ProjectId, ProgressPermissions.View, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<ProgressUpdateDto>(notAllowed);
        }

        return Result.Success(ToDto(update));
    }

    public async Task<Result<ProgressUpdateDto>> CreateAsync(CreateProgressUpdateRequest request, CancellationToken cancellationToken)
    {
        if (await permissions.RequireAsync(PermissionScope.Project, request.ProjectId, ProgressPermissions.Create, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<ProgressUpdateDto>(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(request.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure<ProgressUpdateDto>(locked);
        }

        if (await ownership.ContributeAsync(request.ProjectId, cancellationToken) is { } notContributor)
        {
            return Result.Failure<ProgressUpdateDto>(notContributor);
        }

        var update = new ProgressUpdate(Guid.NewGuid(), request.TenantId, request.ProjectId, request.RegisterDate, request.PlannedProgress, request.ActualProgress);
        update.UpdateDetails(request.StatusDescription, request.PlannedProgress, request.ActualProgress, request.DelayReasons);

        await repository.AddAsync(update, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(ToDto(update));
    }

    public async Task<Result<ProgressUpdateDto>> UpdateAsync(Guid id, UpdateProgressUpdateRequest request, CancellationToken cancellationToken)
    {
        var update = await repository.GetByIdAsync(id, cancellationToken);
        if (update is null)
        {
            return Result.Failure<ProgressUpdateDto>(Error.NotFound("Progress update not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, update.ProjectId, ProgressPermissions.Edit, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<ProgressUpdateDto>(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(update.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure<ProgressUpdateDto>(locked);
        }

        if (await ownership.ModifyAsync(update.ProjectId, update.CreatedByUserId, cancellationToken) is { } notOwner)
        {
            return Result.Failure<ProgressUpdateDto>(notOwner);
        }

        // An item with its approvers is neither edited nor sent again until it is decided.
        if (update.ApprovalStatus == ApprovalStatus.PendingApproval)
        {
            return Result.Failure<ProgressUpdateDto>(ApprovalErrors.PendingEdit);
        }

        update.UpdateDetails(request.StatusDescription, request.PlannedProgress, request.ActualProgress, request.DelayReasons);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(ToDto(update));
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var progressUpdate = await repository.GetByIdAsync(id, cancellationToken);
        if (progressUpdate is null)
        {
            return Result.Failure(Error.NotFound("Progress update not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, progressUpdate.ProjectId, ProgressPermissions.Delete, cancellationToken) is { } notAllowed)
        {
            return Result.Failure(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(progressUpdate.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure(locked);
        }

        if (await ownership.ModifyAsync(progressUpdate.ProjectId, progressUpdate.CreatedByUserId, cancellationToken) is { } notOwner)
        {
            return Result.Failure(notOwner);
        }

        // An approval request is already open for this progress update; deleting it now would leave the
        // workflow instance pointing at a subject that no longer exists.
        if (progressUpdate.ApprovalStatus == ApprovalStatus.PendingApproval)
        {
            return Result.Failure(Error.Conflict("A progress update that is pending approval cannot be deleted."));
        }

        await repository.RemoveAsync(progressUpdate, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<ProgressUpdateDto>> SubmitForApprovalAsync(Guid id, CancellationToken cancellationToken)
    {
        var update = await repository.GetByIdAsync(id, cancellationToken);
        if (update is null)
        {
            return Result.Failure<ProgressUpdateDto>(Error.NotFound("Progress update not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, update.ProjectId, ProgressPermissions.Submit, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<ProgressUpdateDto>(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(update.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure<ProgressUpdateDto>(locked);
        }

        if (await ownership.ModifyAsync(update.ProjectId, update.CreatedByUserId, cancellationToken) is { } notOwner)
        {
            return Result.Failure<ProgressUpdateDto>(notOwner);
        }

        // An item with its approvers is neither edited nor sent again until it is decided.
        if (update.ApprovalStatus == ApprovalStatus.PendingApproval)
        {
            return Result.Failure<ProgressUpdateDto>(ApprovalErrors.AlreadyPending);
        }

        var subject = new ApprovalSubject("ProgressUpdate", update.Id, update.TenantId, ScopeType: "Project", ScopeId: update.ProjectId);
        var outcome = await approvalRequester.RequestApprovalAsync(subject, cancellationToken);

        if (outcome == ApprovalRequestOutcome.Submitted)
        {
            update.MarkPendingApproval();
        }
        else
        {
            update.Approve();
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(ToDto(update));
    }

    private static ProgressUpdateDto ToDto(ProgressUpdate update) => new(
        update.Id, update.TenantId, update.ProjectId, update.StatusDescription, update.RegisterDate,
        update.PlannedProgress, update.ActualProgress, update.ConfirmedProgress, update.DelayReasons,
        update.Deviation, update.PerformanceClassification, update.ApprovalStatus, update.CreatedByUserId);
}
