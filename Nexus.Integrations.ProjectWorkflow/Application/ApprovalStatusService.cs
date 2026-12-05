using Nexus.Workflow.Application;
using Nexus.Workflow.Domain;
using Nexus.ProjectManagement.Core.Application;
using NexusCore.Application.Approvals;
using NexusCore.Application.Common;
using NexusCore.SharedKernel.Results;
using NexusCore.Application.Identity.Interfaces;
using NexusCore.Application.Identity.Permissions;

namespace Nexus.Integrations.ProjectWorkflow.Application;

public sealed record ApprovalStatusStepDto(int Order, string Title, string? ApproverName, string State, DateTimeOffset? ReceivedAtUtc);

public sealed record ApprovalStatusDecisionDto(
    int StepOrder, string Result, string? ActorName, string? OnBehalfOfName, string? Comment, DateTimeOffset DecidedAtUtc);

public sealed record ApprovalStatusRequestDto(
    Guid InstanceId, string Status, int TotalSteps, int CurrentStepOrder, string? SubmittedByName, DateTimeOffset? SubmittedAtUtc,
    string? WorkflowScope, bool IsLatest, IReadOnlyList<ApprovalStatusStepDto> Steps, IReadOnlyList<ApprovalStatusDecisionDto> Decisions);

/// <summary>Every request of this subject, newest first (the first is the one the screen is about); older ones are history.</summary>
public sealed record ApprovalStatusDto(Guid ProjectId, string SubjectType, Guid SubjectId, IReadOnlyList<ApprovalStatusRequestDto> Requests);

public interface IApprovalStatusService
{
    Task<Result<ApprovalStatusDto>> GetAsync(Guid tenantId, Guid projectId, string subjectType, Guid subjectId, CancellationToken cancellationToken);
}

/// <summary>
/// Read-only: shows the approval requests of one thing exactly as they were started (the instance's own step snapshot), never the
/// project's current rules. The thing must belong to the project it is asked under and the caller must hold that kind's View there.
/// </summary>
public sealed class ApprovalStatusService(
    IWorkflowInstanceRepository instances,
    IWorkflowDefinitionRepository definitions,
    IEnumerable<IApprovalSubjectLocator> locators,
    IScopedPermissionAuthorizer? permissions,
    IProjectService projects,
    IUserDirectory users) : IApprovalStatusService
{
    public async Task<Result<ApprovalStatusDto>> GetAsync(Guid tenantId, Guid projectId, string subjectType, Guid subjectId, CancellationToken cancellationToken)
    {
        var notFound = Result.Failure<ApprovalStatusDto>(Error.NotFound("درخواست تأییدی برای این مورد یافت نشد."));
        var locator = locators.FirstOrDefault(l => l.Handles(subjectType));
        if (locator is null)
        {
            return notFound;
        }

        var location = await locator.LocateAsync(subjectType, subjectId, cancellationToken);
        // The same answer for "no such thing" and "belongs to another project", so a guessed id reveals nothing.
        if (location is null || location.ProjectId != projectId)
        {
            return notFound;
        }

        if (location.ViewPermission is null)
        {
            var visible = await projects.GetAsync(projectId, cancellationToken);
            if (visible.IsFailure)
            {
                return notFound;
            }
        }
        else if (await permissions.RequireAsync(PermissionScope.Project, projectId, location.ViewPermission, cancellationToken) is { } denied)
        {
            return Result.Failure<ApprovalStatusDto>(denied);
        }

        var found = await instances.ListForSubjectsAsync(tenantId, subjectType, [subjectId], cancellationToken);
        var ordered = found.OrderByDescending(i => i.CreatedAtUtc).ToList();

        var userIds = ordered
            .SelectMany(i => (i.GetSteps() ?? []).Select(s => s.ApproverUserId)
                .Concat(i.Decisions.SelectMany(d => new Guid?[] { d.DecidedByUserId, d.OnBehalfOfUserId }))
                .Append(i.SubmittedByUserId))
            .Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
        var names = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : (await users.GetUsersAsync(userIds, cancellationToken)).ToDictionary(u => u.Id, u => u.DisplayName);
        string? Name(Guid? id) => id is { } v && names.TryGetValue(v, out var n) ? n : null;

        var scopes = new Dictionary<Guid, string?>();
        var requests = new List<ApprovalStatusRequestDto>();
        foreach (var instance in ordered)
        {
            if (!scopes.TryGetValue(instance.WorkflowDefinitionId, out var scope))
            {
                scope = (await definitions.GetByIdAsync(instance.WorkflowDefinitionId, cancellationToken))?.ScopeType;
                scopes[instance.WorkflowDefinitionId] = scope;
            }

            var decisions = instance.Decisions.OrderBy(d => d.DecidedAtUtc).ToList();
            var steps = (instance.GetSteps() ?? []).OrderBy(s => s.Order).Select(step =>
            {
                var decision = decisions.LastOrDefault(d => d.StepOrder == step.Order);
                var state = decision is not null ? (decision.Approved ? "approved" : "rejected")
                    : instance.Status == WorkflowInstanceStatus.InProgress && step.Order == instance.CurrentStepOrder ? "current"
                    : instance.Status is WorkflowInstanceStatus.Withdrawn ? "cancelled" : "waiting";
                // A step's turn began when the one before it was decided (or when the request was made, for the first).
                var received = step.Order <= 1 ? instance.CreatedAtUtc
                    : decisions.LastOrDefault(d => d.StepOrder == step.Order - 1 && d.Approved)?.DecidedAtUtc;
                return new ApprovalStatusStepDto(step.Order, step.Name, Name(step.ApproverUserId), state, state == "waiting" ? null : received);
            }).ToList();

            requests.Add(new ApprovalStatusRequestDto(
                instance.Id, instance.Status.ToString(), instance.TotalSteps, instance.CurrentStepOrder,
                Name(instance.SubmittedByUserId), instance.CreatedAtUtc, scope, instance == ordered[0], steps,
                decisions.Select(d => new ApprovalStatusDecisionDto(
                    d.StepOrder, d.Approved ? "approved" : "rejected", Name(d.DecidedByUserId), Name(d.OnBehalfOfUserId), d.Comment, d.DecidedAtUtc)).ToList()));
        }

        return Result.Success(new ApprovalStatusDto(projectId, subjectType, subjectId, requests));
    }
}
