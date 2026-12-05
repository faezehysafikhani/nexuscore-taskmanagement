using Nexus.ProjectManagement.Waterfall.Application.Dtos;
using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.Waterfall.Application;

public interface IScheduleChangeService
{
    /// <summary>
    /// Saves everything the user changed in the project's schedule as one unit: validated as a whole, then - depending on whether the
    /// project's schedule needs approval - applied at once or kept as a proposal that is sent to the approvers (the schedule is then
    /// locked). Nothing is partly saved.
    /// </summary>
    Task<Result<SaveScheduleChangesResult>> SaveAsync(SaveScheduleChangesRequest request, CancellationToken cancellationToken);

    /// <summary>A proposal with its change set (for the approvers and for the schedule tab's pending / refused notice).</summary>
    /// <summary>The summaries of many proposals in one call (the approval centre's rows); those in projects the user may not view are left out.</summary>
    Task<Result<IReadOnlyList<ScheduleRevisionBriefDto>>> GetRevisionBriefsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    Task<Result<ScheduleRevisionDto>> GetRevisionAsync(Guid revisionId, CancellationToken cancellationToken);

    /// <summary>
    /// The approvers approved the proposal: apply all of it in one transaction. Internal (called by the approval handler): the sender's
    /// permissions are not asked again. A proposal that can no longer be applied is marked failed and changes nothing.
    /// </summary>
    Task<Result> ApplyApprovedAsync(Guid revisionId, CancellationToken cancellationToken);

    /// <summary>An approver refused the proposal: the schedule stays as it was and is unlocked.</summary>
    Task RejectAsync(Guid revisionId, string? comment, CancellationToken cancellationToken);
}
