using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusCore.Application.Approvals;
using NexusCore.SharedKernel.Domain;

namespace Nexus.ProjectManagement.Waterfall.Application.EventHandlers;

/// <summary>
/// The last step of a schedule proposal's approval was approved: all of its changes become the project's schedule, in one transaction.
/// A proposal that can no longer be applied changes nothing and is marked failed (the schedule is unlocked; the proposal is kept for
/// correction) - the approval is never left saying "approved" over a schedule that was applied in part.
/// </summary>
public sealed class ScheduleRevisionApprovalGrantedHandler(
    IScheduleChangeService service, IServiceScopeFactory scopes, ILogger<ScheduleRevisionApprovalGrantedHandler> logger)
    : IDomainEventHandler<ApprovalGranted>
{
    public async Task HandleAsync(ApprovalGranted domainEvent, CancellationToken cancellationToken)
    {
        if (domainEvent.SubjectType != ScheduleChangeService.SubjectType)
        {
            return;
        }

        try
        {
            await service.ApplyApprovedAsync(domainEvent.SubjectId, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Applying the approved schedule proposal {Revision} failed; it is marked failed and the schedule is unchanged.", domainEvent.SubjectId);
            // The failed attempt left its changes in this scope's tracker: record the failure from a scope of its own.
            await using var scope = scopes.CreateAsyncScope();
            var revisions = scope.ServiceProvider.GetRequiredService<IScheduleRevisionRepository>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IWaterfallUnitOfWork>();
            var revision = await revisions.GetByIdAsync(domainEvent.SubjectId, CancellationToken.None);
            if (revision is { Status: Domain.ScheduleRevisionStatus.Pending })
            {
                revision.MarkFailed("تغییرات تأییدشده به‌دلیل خطای سیستمی اعمال نشد؛ زمان‌بندی تغییری نکرد.", DateTimeOffset.UtcNow);
                await unitOfWork.SaveChangesAsync(CancellationToken.None);
            }
        }
    }
}

/// <summary>An approver refused the proposal: the schedule stays as it was and is unlocked; the proposal stays with the reason.</summary>
public sealed class ScheduleRevisionApprovalRejectedHandler(IScheduleChangeService service) : IDomainEventHandler<ApprovalRejected>
{
    public async Task HandleAsync(ApprovalRejected domainEvent, CancellationToken cancellationToken)
    {
        if (domainEvent.SubjectType != ScheduleChangeService.SubjectType)
        {
            return;
        }

        await service.RejectAsync(domainEvent.SubjectId, domainEvent.Comment, cancellationToken);
    }
}
