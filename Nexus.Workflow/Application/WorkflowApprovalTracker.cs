using Nexus.Workflow.Domain;
using NexusCore.Application.Approvals;

namespace Nexus.Workflow.Application;

/// <summary>Workflow's answer to <see cref="IApprovalTracker"/>: the newest instance of a subject, and withdrawing running ones.</summary>
public sealed class WorkflowApprovalTracker(IWorkflowInstanceRepository repository, IWorkflowUnitOfWork unitOfWork) : IApprovalTracker
{
    public async Task<ApprovalRunSnapshot?> GetLatestAsync(ApprovalSubject subject, CancellationToken cancellationToken) =>
        SnapshotOf(await repository.ListForSubjectsAsync(subject.TenantId, subject.SubjectType, [subject.SubjectId], cancellationToken));

    /// <summary>One query per kind of subject (not per subject): what a list of projects needs to see which approvals are still running.</summary>
    public async Task<IReadOnlyDictionary<Guid, ApprovalRunSnapshot?>> GetLatestForAsync(IReadOnlyCollection<ApprovalSubject> subjects, CancellationToken cancellationToken)
    {
        var answers = new Dictionary<Guid, ApprovalRunSnapshot?>();
        foreach (var group in subjects.GroupBy(subject => (subject.TenantId, subject.SubjectType)))
        {
            var ids = group.Select(subject => subject.SubjectId).Distinct().ToList();
            var instances = await repository.ListForSubjectsAsync(group.Key.TenantId, group.Key.SubjectType, ids, cancellationToken);
            var bySubject = instances.GroupBy(instance => instance.SubjectId).ToDictionary(g => g.Key, g => (IReadOnlyList<WorkflowInstance>)g.ToList());
            foreach (var id in ids)
            {
                answers[id] = SnapshotOf(bySubject.GetValueOrDefault(id) ?? []);
            }
        }

        return answers;
    }

    private static ApprovalRunSnapshot? SnapshotOf(IReadOnlyList<WorkflowInstance> instances)
    {
        // One still running wins; otherwise the newest (by start, then by its last decision).
        var latest = instances.FirstOrDefault(i => i.Status == WorkflowInstanceStatus.InProgress)
            ?? instances.OrderByDescending(i => i.CreatedAtUtc)
                .ThenByDescending(i => i.Decisions.Select(d => (DateTimeOffset?)d.DecidedAtUtc).Max())
                .FirstOrDefault();
        if (latest is null)
        {
            return null;
        }

        var lastDecision = latest.Decisions.OrderBy(d => d.DecidedAtUtc).LastOrDefault();
        var state = latest.Status switch
        {
            WorkflowInstanceStatus.Approved => ApprovalRunState.Approved,
            WorkflowInstanceStatus.Rejected => ApprovalRunState.Rejected,
            WorkflowInstanceStatus.Withdrawn => ApprovalRunState.Withdrawn,
            _ => ApprovalRunState.InProgress
        };
        return new ApprovalRunSnapshot(state, lastDecision?.Comment, lastDecision?.DecidedAtUtc);
    }

    public async Task<int> WithdrawAsync(ApprovalSubject subject, CancellationToken cancellationToken)
    {
        var instances = await repository.ListForSubjectsAsync(subject.TenantId, subject.SubjectType, [subject.SubjectId], cancellationToken);
        var withdrawn = instances.Count(instance => instance.Withdraw());
        if (withdrawn > 0)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return withdrawn;
    }
}
