using Microsoft.EntityFrameworkCore;
using Nexus.Workflow.Application;
using Nexus.Workflow.Domain;

namespace Nexus.Workflow.Infrastructure;

public sealed class WorkflowInstanceRepository(WorkflowDbContext dbContext, NexusCore.SharedKernel.Interfaces.ICurrentUserContext? currentUser = null) : IWorkflowInstanceRepository
{
    public Task<WorkflowInstance?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        // M7: by id, only within the signed-in user's organization (no user, e.g. a background job: unrestricted).
        var tenant = currentUser?.TenantId;
        return dbContext.WorkflowInstances.Include(i => i.Decisions).SingleOrDefaultAsync(i => i.Id == id && (tenant == null || i.TenantId == tenant), cancellationToken);
    }

    public Task<WorkflowInstance?> GetActiveForSubjectAsync(string subjectType, Guid subjectId, CancellationToken cancellationToken) =>
        dbContext.WorkflowInstances
            .Include(i => i.Decisions)
            .Where(i => i.SubjectType == subjectType && i.SubjectId == subjectId && i.Status == WorkflowInstanceStatus.InProgress)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<WorkflowInstance>> ListForSubjectsAsync(
        Guid tenantId, string subjectType, IReadOnlyCollection<Guid> subjectIds, CancellationToken cancellationToken) =>
        await dbContext.WorkflowInstances
            .Include(i => i.Decisions)
            .Where(i => i.TenantId == tenantId && i.SubjectType == subjectType && subjectIds.Contains(i.SubjectId))
            .OrderByDescending(i => i.CreatedAtUtc)
            .ToListAsync(cancellationToken);

    public Task<IReadOnlyList<WorkflowInstance>> ListPendingForApproverAsync(Guid tenantId, Guid approverUserId, CancellationToken cancellationToken) =>
        ListPendingForApproverAsync(tenantId, approverUserId, [], cancellationToken);

    public Task<IReadOnlyList<WorkflowInstance>> ListPendingForApproverAsync(
        Guid tenantId, Guid approverUserId, IReadOnlyCollection<ActingFor> actingFor, CancellationToken cancellationToken) =>
        PendingForApproverAsync(tenantId, approverUserId, actingFor, forCount: false, cancellationToken);

    /// <summary>The menu number: the same rule as the list, without loading the decisions or tracking the rows.</summary>
    public async Task<int> CountPendingForApproverAsync(
        Guid tenantId, Guid approverUserId, IReadOnlyCollection<ActingFor> actingFor, CancellationToken cancellationToken) =>
        (await PendingForApproverAsync(tenantId, approverUserId, actingFor, forCount: true, cancellationToken)).Count;

    private async Task<IReadOnlyList<WorkflowInstance>> PendingForApproverAsync(
        Guid tenantId, Guid approverUserId, IReadOnlyCollection<ActingFor> actingFor, bool forCount, CancellationToken cancellationToken)
    {
        var query = forCount ? dbContext.WorkflowInstances.AsNoTracking() : dbContext.WorkflowInstances.Include(i => i.Decisions);
        var pending = await query
            .Where(i => i.TenantId == tenantId && i.Status == WorkflowInstanceStatus.InProgress)
            .ToListAsync(cancellationToken);

        if (pending.Count == 0)
        {
            return pending;
        }

        // Only approvals older than the step snapshot need their definition.
        var definitionIds = pending.Where(i => i.GetSteps() is null).Select(i => i.WorkflowDefinitionId).Distinct().ToList();
        var definitions = definitionIds.Count == 0
            ? new Dictionary<Guid, WorkflowDefinition>()
            : await dbContext.WorkflowDefinitions.AsNoTracking()
                .Include(d => d.Steps)
                .Where(d => definitionIds.Contains(d.Id))
                .ToDictionaryAsync(d => d.Id, cancellationToken);

        // Filtered in memory: pending-approval volume per tenant is small, and this avoids a
        // fragile multi-table LINQ-to-SQL join over a computed "current step" concept.
        return pending.Where(instance =>
        {
            // The approver the approval captured when it started; approvals older than that read the definition.
            Guid? designated;
            if (instance.GetSteps() is { } snapshot)
            {
                var snapshotStep = snapshot.SingleOrDefault(step => step.Order == instance.CurrentStepOrder);
                if (snapshotStep is null)
                {
                    return false;
                }

                designated = snapshotStep.ApproverUserId;
            }
            else
            {
                if (!definitions.TryGetValue(instance.WorkflowDefinitionId, out var definition))
                {
                    return false;
                }

                var currentStep = definition.Steps.SingleOrDefault(step => step.Order == instance.CurrentStepOrder);
                if (currentStep is null)
                {
                    return false;
                }

                designated = currentStep.ApproverUserId;
            }

            if (designated is null || designated == approverUserId)
            {
                return true;
            }

            // A step designated to someone the user is standing in for today.
            return actingFor.Any(a => a.DelegatorUserId == designated && (a.SubjectType is null || a.SubjectType == instance.SubjectType));
        }).ToList();
    }

    public Task<int> CountInProgressAsync(Guid tenantId, CancellationToken cancellationToken) =>
        dbContext.WorkflowInstances.CountAsync(i => i.TenantId == tenantId && i.Status == WorkflowInstanceStatus.InProgress, cancellationToken);

    public async Task AddAsync(WorkflowInstance instance, CancellationToken cancellationToken)
    {
        await dbContext.WorkflowInstances.AddAsync(instance, cancellationToken);
    }
}
