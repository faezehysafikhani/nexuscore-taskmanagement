using Nexus.TaskManagement.Domain;

namespace Nexus.TaskManagement.Application.Dtos;

/// <summary>
/// One part of a split task: a new task of its own. What it does not say it takes from the task being split
/// (priority, due date and time); the people are the ones the part is given to - the person splitting may
/// keep a part by naming themselves. <see cref="FileLinkIds"/> are the attachments of the split task (the ids
/// its Files list shows) the part gets a copy of; none means no attachments.
/// </summary>
public sealed record SplitTaskPart(
    string Title,
    string? Description = null,
    DateOnly? DueDate = null,
    TimeOnly? DueTime = null,
    TaskPriority? Priority = null,
    IReadOnlyList<Guid>? ResponsibleUserIds = null,
    Guid? AssignedUserGroupId = null,
    IReadOnlyList<Guid>? FileLinkIds = null);

public sealed record SplitTaskRequest(IReadOnlyList<SplitTaskPart> Parts, string? Note = null);

public sealed record SplitTaskResultDto(Guid TaskId, IReadOnlyList<Guid> PartIds);

/// <summary>A part of a split task, as the split task lists it.</summary>
public sealed record SplitPartDto(Guid Id, string Title, TaskItemStatus Status, DateOnly DueDate, UserSummaryDto? Responsible);

/// <summary>The task a part came from.</summary>
public sealed record SplitSourceDto(Guid Id, string Title, TaskItemStatus Status);

/// <summary>
/// The split side of a task: on a split task its parts and how many are done, on a part the task it came from.
/// Filled only for those two kinds of task (most tasks have none, and cost nothing for it).
/// Strictly by what the signed-in user may see: <see cref="Parts"/> are only the parts they may open (the others are
/// only counted, in <see cref="TotalParts"/> and <see cref="CompletedParts"/>), and <see cref="Source"/> is the task
/// a part came from only if they may open that one - <see cref="FromSplit"/> says it is a part either way.
/// </summary>
public sealed record TaskSplitDto(
    DateTimeOffset? SplitAtUtc,
    SplitSourceDto? Source,
    IReadOnlyList<SplitPartDto> Parts,
    int CompletedParts,
    int TotalParts = 0,
    bool FromSplit = false);
