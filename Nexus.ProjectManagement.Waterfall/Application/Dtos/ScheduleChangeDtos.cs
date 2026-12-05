using System.Text.Json;
using Nexus.ProjectManagement.Waterfall.Domain;

namespace Nexus.ProjectManagement.Waterfall.Application.Dtos;

/// <summary>
/// One activity of a change set. An existing activity carries its <see cref="Id"/> and only the fields that changed; a new one carries a
/// <see cref="ClientId"/> (any text that is not an id, unique within the change set) and every field it has. A parent or a link may name
/// a new activity by its client id. Fields (JSON names): name, description, parentId, responsibleUserId, approverUserId, durationDays,
/// manHours, weight, isMilestone, cost, importance, complexity, position.
/// </summary>
public sealed record ScheduleActivityChange(Guid? Id, string? ClientId, Dictionary<string, JsonElement>? Fields);

/// <summary>The predecessor of an activity after the save (null predecessor: it has none). Names are ids or client ids.</summary>
public sealed record ScheduleDependencyChange(string SuccessorId, string? PredecessorId, DependencyType Type = DependencyType.FinishToStart, int LagDays = 0);

/// <summary>Everything the user changed in the schedule since opening it, as one unit. BaseVersion is the version the plan was read with.</summary>
public sealed record SaveScheduleChangesRequest(
    Guid ProjectId, string? BaseVersion,
    IReadOnlyList<ScheduleActivityChange>? Activities,
    IReadOnlyList<Guid>? DeletedActivityIds,
    IReadOnlyList<ScheduleDependencyChange>? Dependencies);

public enum ScheduleSaveOutcome
{
    /// <summary>Nothing differed from the stored schedule, so nothing was saved or sent.</summary>
    Unchanged = 0,

    /// <summary>No approval is required for the project's schedule: the changes are part of it now.</summary>
    Saved = 1,

    /// <summary>The changes are saved as a proposal and sent to the approvers; the schedule is locked until they decide.</summary>
    SubmittedForApproval = 2
}

/// <param name="NewIds">Client id of each new activity -> the id it was given (when it was applied now; empty while it is with the approvers).</param>
public sealed record SaveScheduleChangesResult(
    ScheduleSaveOutcome Outcome, Guid? RevisionId, IReadOnlyDictionary<string, Guid> NewIds, ProjectPlanDto Plan);

/// <summary>A proposal as the approvers and the schedule tab see it: who sent it, what it holds, and the change set itself.</summary>
public sealed record ScheduleRevisionDto(
    Guid Id, Guid ProjectId, Guid? SubmittedByUserId, DateTimeOffset CreatedAtUtc, ScheduleRevisionStatus Status,
    int AddedCount, int ChangedCount, int RemovedCount, string? DecisionComment, DateTimeOffset? DecidedAtUtc,
    string BaseVersion, JsonElement Changes);

public sealed record ScheduleRevisionBriefDto(Guid Id, Guid ProjectId, int AddedCount, int ChangedCount, int RemovedCount);

public sealed record ScheduleRevisionBriefsRequest(IReadOnlyList<Guid> Ids);

/// <summary>The summary of a pending or refused proposal inside the plan (the change set is read separately).</summary>
public sealed record ScheduleRevisionSummaryDto(
    Guid Id, Guid? SubmittedByUserId, DateTimeOffset CreatedAtUtc, ScheduleRevisionStatus Status,
    int AddedCount, int ChangedCount, int RemovedCount, string? DecisionComment);
