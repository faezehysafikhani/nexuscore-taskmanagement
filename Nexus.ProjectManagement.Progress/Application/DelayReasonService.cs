using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Progress.Application.Dtos;
using Nexus.ProjectManagement.Progress.Domain;
using Nexus.ProjectManagement.Progress.Permissions;
using NexusCore.Application.Approvals;
using NexusCore.Application.Identity.Permissions;
using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.Progress.Application;

/// <summary>Fully usable without Workflow, using the same optional-approval pattern as
/// <see cref="ProgressService"/>: when no approval backend is installed, submitting a delay
/// reason approves it directly.</summary>
public sealed class DelayReasonService(
    IDelayReasonRepository repository,
    IProgressUnitOfWork unitOfWork,
    IApprovalRequester approvalRequester,
    IProjectOwnershipAuthorizer? ownership = null,
    IScopedPermissionAuthorizer? permissions = null,
    IProjectReadinessGate? readiness = null) : IDelayReasonService
{
    public const string SubjectType = "DelayReason";

    public async Task<Result<IReadOnlyList<DelayReasonDto>>> ListForProjectsAsync(ListDelayReasonsForProjectsRequest request, CancellationToken cancellationToken)
    {
        // Only the projects whose delay reasons the person may see; the others are left out rather than failing the list.
        var ids = (await permissions.FilterAsync(PermissionScope.Project, request.ProjectIds.Distinct(), DelayReasonPermissions.View, cancellationToken)).ToList();
        if (ids.Count == 0)
        {
            return Result.Success<IReadOnlyList<DelayReasonDto>>([]);
        }

        var items = await ownership.VisibleAsync(await repository.ListByProjectsAsync(ids, cancellationToken), x => x.ProjectId, x => x.ApprovalStatus == ApprovalStatus.NotSubmitted, x => x.CreatedByUserId, cancellationToken);
        return Result.Success<IReadOnlyList<DelayReasonDto>>(items.Select(ToDto).ToList());
    }

    public async Task<Result<IReadOnlyList<DelayReasonDto>>> ListByProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (await permissions.RequireAsync(PermissionScope.Project, projectId, DelayReasonPermissions.View, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<IReadOnlyList<DelayReasonDto>>(notAllowed);
        }

        var reasons = await ownership.VisibleAsync(await repository.ListByProjectAsync(projectId, cancellationToken), x => x.ProjectId, x => x.ApprovalStatus == ApprovalStatus.NotSubmitted, x => x.CreatedByUserId, cancellationToken);
        return Result.Success<IReadOnlyList<DelayReasonDto>>(reasons.Select(ToDto).ToList());
    }

    public async Task<Result<DelayReasonDto>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var reason = await repository.GetByIdAsync(id, cancellationToken);
        if (reason is null)
        {
            return Result.Failure<DelayReasonDto>(Error.NotFound("Delay reason not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, reason.ProjectId, DelayReasonPermissions.View, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<DelayReasonDto>(notAllowed);
        }

        return Result.Success(ToDto(reason));
    }

    public async Task<Result<DelayReasonDto>> CreateAsync(CreateDelayReasonRequest request, CancellationToken cancellationToken)
    {
        if (await permissions.RequireAsync(PermissionScope.Project, request.ProjectId, DelayReasonPermissions.Create, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<DelayReasonDto>(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(request.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure<DelayReasonDto>(locked);
        }

        if (await ownership.ContributeAsync(request.ProjectId, cancellationToken) is { } denied)
        {
            return Result.Failure<DelayReasonDto>(denied);
        }

        if (string.IsNullOrWhiteSpace(request.Description))
        {
            return Result.Failure<DelayReasonDto>(Error.Validation("Description is required."));
        }

        var reason = new DelayReason(Guid.NewGuid(), request.TenantId, request.ProjectId, request.RegisterDate, request.RootCause, request.Description);
        reason.UpdateDetails(request.RegisterDate, request.RootCause, request.Description, request.TimeImpactDays, request.CostImpact, request.CorrectiveAction, request.ActivityId);

        await repository.AddAsync(reason, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(ToDto(reason));
    }

    public async Task<Result<DelayReasonDto>> UpdateAsync(Guid id, UpdateDelayReasonRequest request, CancellationToken cancellationToken)
    {
        var reason = await repository.GetByIdAsync(id, cancellationToken);
        if (reason is null)
        {
            return Result.Failure<DelayReasonDto>(Error.NotFound("Delay reason not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, reason.ProjectId, DelayReasonPermissions.Edit, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<DelayReasonDto>(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(reason.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure<DelayReasonDto>(locked);
        }

        if (await ownership.ModifyAsync(reason.ProjectId, reason.CreatedByUserId, cancellationToken) is { } denied)
        {
            return Result.Failure<DelayReasonDto>(denied);
        }

        // An item with its approvers is neither edited nor sent again until it is decided.
        if (reason.ApprovalStatus == ApprovalStatus.PendingApproval)
        {
            return Result.Failure<DelayReasonDto>(ApprovalErrors.PendingEdit);
        }

        if (string.IsNullOrWhiteSpace(request.Description))
        {
            return Result.Failure<DelayReasonDto>(Error.Validation("Description is required."));
        }

        reason.UpdateDetails(request.RegisterDate, request.RootCause, request.Description, request.TimeImpactDays, request.CostImpact, request.CorrectiveAction, request.ActivityId);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(ToDto(reason));
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var reason = await repository.GetByIdAsync(id, cancellationToken);
        if (reason is null)
        {
            return Result.Failure(Error.NotFound("Delay reason not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, reason.ProjectId, DelayReasonPermissions.Delete, cancellationToken) is { } notAllowed)
        {
            return Result.Failure(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(reason.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure(locked);
        }

        if (await ownership.ModifyAsync(reason.ProjectId, reason.CreatedByUserId, cancellationToken) is { } denied)
        {
            return Result.Failure(denied);
        }

        // An approval request is already open for this delay reason; deleting it now would leave the
        // workflow instance pointing at a subject that no longer exists.
        if (reason.ApprovalStatus == ApprovalStatus.PendingApproval)
        {
            return Result.Failure(Error.Conflict("A delay reason that is pending approval cannot be deleted."));
        }

        await repository.RemoveAsync(reason, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<DelayReasonDto>> SubmitForApprovalAsync(Guid id, CancellationToken cancellationToken)
    {
        var reason = await repository.GetByIdAsync(id, cancellationToken);
        if (reason is null)
        {
            return Result.Failure<DelayReasonDto>(Error.NotFound("Delay reason not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, reason.ProjectId, DelayReasonPermissions.Submit, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<DelayReasonDto>(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(reason.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure<DelayReasonDto>(locked);
        }

        if (await ownership.ModifyAsync(reason.ProjectId, reason.CreatedByUserId, cancellationToken) is { } denied)
        {
            return Result.Failure<DelayReasonDto>(denied);
        }

        // An item with its approvers is neither edited nor sent again until it is decided.
        if (reason.ApprovalStatus == ApprovalStatus.PendingApproval)
        {
            return Result.Failure<DelayReasonDto>(ApprovalErrors.AlreadyPending);
        }

        var subject = new ApprovalSubject(SubjectType, reason.Id, reason.TenantId, ScopeType: "Project", ScopeId: reason.ProjectId);
        var outcome = await approvalRequester.RequestApprovalAsync(subject, cancellationToken);

        if (outcome == ApprovalRequestOutcome.Submitted)
        {
            reason.MarkPendingApproval();
        }
        else
        {
            // No Workflow installed: apply the direct-approve business rule immediately.
            reason.Approve();
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(ToDto(reason));
    }

    private static DelayReasonDto ToDto(DelayReason reason) => new(
        reason.Id, reason.TenantId, reason.ProjectId, reason.RegisterDate, reason.RootCause, reason.Description,
        reason.TimeImpactDays, reason.CostImpact, reason.CorrectiveAction, reason.ApprovalStatus,
        reason.CreatedByUserId, reason.ActivityId);
}
