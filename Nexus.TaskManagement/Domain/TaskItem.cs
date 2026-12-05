using NexusCore.Domain.Identity;
using NexusCore.SharedKernel.Domain;

namespace Nexus.TaskManagement.Domain;

/// <summary>
/// The single home for every kind of task: a plain task, a project (IsProject) and a recurring
/// task (the one that owns a <see cref="RepetitiveTask"/> schedule) all live in this table.
///
/// Cross-module policy: User and UserGroup are NexusCore *shared* infrastructure, not another
/// business module, so this entity holds real foreign keys and navigation properties into the
/// identity schema. It holds no reference of any kind into another business module (Chat,
/// Ticketing, Notifications, Events, ProjectManagement, ...).
/// </summary>
public sealed class TaskItem : AuditableEntity<Guid>
{
    private readonly List<SubTask> _subTasks = [];
    private readonly List<TaskAssignee> _assignees = [];
    private readonly List<TaskFile> _files = [];
    private readonly List<TaskTag> _tags = [];

    private TaskItem() : base(Guid.Empty)
    {
        Title = string.Empty;
    }

    public TaskItem(
        Guid id,
        Guid tenantId,
        string title,
        DateOnly dueDate,
        TaskPriority priority,
        bool isProject,
        Guid? ownerUserId = null,
        string? description = null) : base(id)
    {
        TenantId = tenantId;
        Title = title.Trim();
        Description = description;
        if (DueDate != dueDate) OverdueRulesRanAtUtc = null;
        DueDate = dueDate;
        Priority = priority;
        IsProject = isProject;
        OwnerUserId = ownerUserId;
        Status = TaskItemStatus.Todo;
        AllowAssigneeStatusUpdate = true;

        RaiseDomainEvent(new TaskItemCreated(Id, TenantId, Title, IsProject));
    }

    public Guid TenantId { get; private set; }
    public string Title { get; private set; }
    public string? Description { get; private set; }

    /// <summary>false = a plain task, true = a project. A project must always hold at least one SubTask.</summary>
    public bool IsProject { get; private set; }

    public TaskItemStatus Status { get; private set; }
    public TaskPriority Priority { get; private set; }

    public DateOnly DueDate { get; private set; }

    /// <summary>
    /// The time of day on <see cref="DueDate"/> the task is due, as the user picked it (wall-clock
    /// time, like DueDate is a calendar date). Null when only a date was given; 00:00 is a real
    /// time, not "no time".
    /// </summary>
    public TimeOnly? DueTime { get; private set; }

    public DateTimeOffset? ActualCompletionDateUtc { get; private set; }

    /// <summary>
    /// The due moment the "due soon" reminder was sent for (null: not yet). Set by the reminder
    /// job with a conditional update, so a moved due date is reminded of again.
    /// </summary>
    public DateTimeOffset? DueSoonNotifiedFor { get; private set; }

    /// <summary>The due moment the "overdue" notice was sent for; once per due moment.</summary>
    public DateTimeOffset? OverdueNotifiedFor { get; private set; }

    /// <summary>The task this one was created under (a sub-activity); null for an ordinary task.</summary>
    public Guid? ParentTaskId { get; private set; }

    public void SetParentTask(Guid? parentTaskId) => ParentTaskId = parentTaskId;

    /// <summary>
    /// Changes with every save (SQL Server rowversion). A client that sends back the value it read is refused when
    /// someone saved in between, instead of silently overwriting that work (CAT-209).
    /// </summary>
    public byte[]? RowVersion { get; private set; }

    /// <summary>
    /// When the task was put in the archive (CAT-210); null for a live task. An archived task is hidden from every
    /// list, report and reminder, keeps all it has, and comes back with <see cref="Restore"/>.
    /// </summary>
    public DateTimeOffset? ArchivedAtUtc { get; private set; }
    public Guid? ArchivedByUserId { get; private set; }

    public bool IsArchived => ArchivedAtUtc is not null;

    public void Archive(Guid? byUserId, DateTimeOffset now)
    {
        ArchivedAtUtc = now;
        ArchivedByUserId = byUserId;
    }

    public void Restore()
    {
        ArchivedAtUtc = null;
        ArchivedByUserId = null;
    }

    /// <summary>
    /// When this task was split into several tasks (null: it was not). A split task stays as the record of what was
    /// asked, but nobody works on it any more - its parts do - so everything that changes it is refused; its status
    /// follows its parts (see <see cref="SplitFromTaskId"/>).
    /// </summary>
    public DateTimeOffset? SplitAtUtc { get; private set; }

    /// <summary>The task this one is a part of, when it was made by splitting another (null for every other task).</summary>
    public Guid? SplitFromTaskId { get; private set; }

    public bool IsSplit => SplitAtUtc is not null;

    public void MarkSplit(DateTimeOffset nowUtc) => SplitAtUtc = nowUtc;

    public void SetSplitSource(Guid taskId) => SplitFromTaskId = taskId;

    public Guid? OwnerUserId { get; private set; }
    public User? OwnerUser { get; private set; }

    /// <summary>
    /// Owned through a post (tasks given to posts): while the post is vacant the task has no owner
    /// but is still not open to everyone, as tasks without an owner otherwise are.
    /// </summary>
    public bool OwnerHeldByPost { get; private set; }

    public Guid? AssignedUserId { get; private set; }
    public User? AssignedUser { get; private set; }

    /// <summary>The UI calls this a "Team"; in NexusCore it is a UserGroup.</summary>
    public Guid? AssignedUserGroupId { get; private set; }
    public UserGroup? AssignedUserGroup { get; private set; }

    public bool AllowAssigneeStatusUpdate { get; private set; }

    // Project charter - the UI's projectCharter object, flattened.
    public string? CharterDescription { get; private set; }
    public string? CharterProjectManager { get; private set; }
    public DateOnly? CharterStartDate { get; private set; }
    public DateOnly? CharterEndDate { get; private set; }

    /// <summary>Wall-clock times on the charter dates, like <see cref="DueTime"/>; null when only a date was given.</summary>
    public TimeOnly? CharterStartTime { get; private set; }
    public TimeOnly? CharterEndTime { get; private set; }

    /// <summary>
    /// The recurrence schedule, when this task repeats. Null for a one-off task, so
    /// "is this task recurring" is answered by this being non-null rather than by a
    /// separate flag that could drift out of step with it.
    /// </summary>
    public RepetitiveTask? Recurrence { get; private set; }

    public IReadOnlyCollection<SubTask> SubTasks => _subTasks.AsReadOnly();
    public IReadOnlyCollection<TaskAssignee> Assignees => _assignees.AsReadOnly();
    public IReadOnlyCollection<TaskFile> Files => _files.AsReadOnly();
    public IReadOnlyCollection<TaskTag> Tags => _tags.AsReadOnly();

    public bool IsRecurring => Recurrence is not null;

    /// <summary>
    /// Everyone responsible for doing the task, each once, <see cref="AssignedUserId"/> first.
    /// Tasks saved before responsibility could be shared have only AssignedUserId.
    /// </summary>
    public IReadOnlyList<Guid> ResponsibleUserIds
    {
        get
        {
            var ids = new List<Guid>();
            if (AssignedUserId is { } primary)
            {
                ids.Add(primary);
            }

            ids.AddRange(_assignees.Where(a => a.IsResponsible && !ids.Contains(a.UserId)).Select(a => a.UserId));
            return ids;
        }
    }

    public bool IsResponsible(Guid userId) => ResponsibleUserIds.Contains(userId);

    /// <summary>
    /// Makes exactly these users responsible (none leaves the task without one - only older
    /// tasks may be like that). The first becomes <see cref="AssignedUserId"/>. Someone no
    /// longer responsible loses the access that came with it; <see cref="AssignUsers"/> decides
    /// who else may see the task.
    /// </summary>
    public void SetResponsibleUsers(IEnumerable<Guid> userIds)
    {
        var ids = userIds.Where(id => id != Guid.Empty).Distinct().ToList();
        AssignedUserId = ids.Count > 0 ? ids[0] : null;

        _assignees.RemoveAll(a => a.IsResponsible && !ids.Contains(a.UserId));
        foreach (var id in ids)
        {
            var row = _assignees.FirstOrDefault(a => a.UserId == id);
            if (row is null)
            {
                _assignees.Add(new TaskAssignee(Guid.NewGuid(), Id, id, isResponsible: true));
            }
            else
            {
                row.SetResponsible(true);
            }
        }
    }

    public void UpdateDetails(
        string title,
        string? description,
        DateOnly dueDate,
        TaskPriority priority,
        Guid? assignedUserId,
        Guid? assignedUserGroupId,
        bool allowAssigneeStatusUpdate)
    {
        Title = title.Trim();
        Description = description;
        DueDate = dueDate;
        Priority = priority;
        AssignedUserGroupId = assignedUserGroupId;
        AllowAssigneeStatusUpdate = allowAssigneeStatusUpdate;

        // The single-responsible form older callers use: naming one of the current responsible
        // people keeps them all (that one first); naming someone else makes them the only one.
        if (assignedUserId != AssignedUserId)
        {
            var current = ResponsibleUserIds;
            if (assignedUserId is { } named && current.Contains(named))
            {
                SetResponsibleUsers(current.Where(id => id != named).Prepend(named));
            }
            else
            {
                SetResponsibleUsers(assignedUserId is { } single ? [single] : []);
            }
        }
    }

    public void SetDueTime(TimeOnly? dueTime) => DueTime = dueTime;

    /// <summary>Hands the task's ownership to the holder of its creator's post (null: the post is vacant).</summary>
    public void SetOwnerByPost(Guid? ownerUserId)
    {
        OwnerUserId = ownerUserId;
        OwnerHeldByPost = true;
    }

    /// <summary>
    /// Someone standing in for a vacant post of the task (جانشین) in place of another: they see it
    /// and comment, nothing more. Someone already on the task otherwise stays as they are.
    /// </summary>
    public void SetActing(Guid? fromUserId, Guid? toUserId, string? note)
    {
        if (fromUserId is { } from)
        {
            _assignees.RemoveAll(a => a.UserId == from && a.IsActing && !a.IsResponsible);
        }

        if (toUserId is { } to && to != OwnerUserId && _assignees.All(a => a.UserId != to))
        {
            var row = new TaskAssignee(Guid.NewGuid(), Id, to);
            row.SetActing(note);
            _assignees.Add(row);
        }
    }

    /// <summary>
    /// After an edit, announces what the responsible people need to know: each newly responsible
    /// person that the task is now theirs, and - when the due date or time moved - those who
    /// stayed responsible (a new one is told the due date anyway). Unchanged values raise
    /// nothing, so edits of other fields stay silent.
    /// </summary>
    public void RecordAssignmentAndDueChanges(IReadOnlyCollection<Guid> previousResponsible, DateOnly previousDueDate, TimeOnly? previousDueTime, Guid? changedByUserId)
    {
        var current = ResponsibleUserIds;
        var previousPrimary = previousResponsible.Count > 0 ? previousResponsible.First() : (Guid?)null;
        foreach (var added in current.Where(id => !previousResponsible.Contains(id)))
        {
            RaiseDomainEvent(new TaskItemAssigneeChanged(Id, TenantId, added, previousPrimary, changedByUserId));
        }

        var kept = current.Where(previousResponsible.Contains).ToList();
        if (kept.Count > 0 && (DueDate != previousDueDate || DueTime != previousDueTime))
        {
            RaiseDomainEvent(new TaskItemDueChanged(Id, TenantId, changedByUserId, kept));
        }
    }

    public void UpdateCharter(string? description, string? projectManager, DateOnly? startDate, DateOnly? endDate)
    {
        CharterDescription = description;
        CharterProjectManager = projectManager;
        CharterStartDate = startDate;
        CharterEndDate = endDate;
    }

    public void SetCharterTimes(TimeOnly? startTime, TimeOnly? endTime)
    {
        CharterStartTime = startTime;
        CharterEndTime = endTime;
    }

    /// <summary>The organization-defined status the task shows, if any; <see cref="Status"/> is then its category.</summary>
    public Guid? CustomStatusId { get; private set; }

    // --- SLA (phase 7): a due moment set by an automation rule; the clock stops while the task is paused ---

    public DateTimeOffset? SlaDueAtUtc { get; private set; }
    public DateTimeOffset? SlaPausedAtUtc { get; private set; }
    public DateTimeOffset? SlaBreachedAtUtc { get; private set; }

    public void StartSla(DateTimeOffset dueAtUtc)
    {
        SlaDueAtUtc = dueAtUtc;
        SlaPausedAtUtc = IsHeldStatus(Status) ? DateTimeOffset.UtcNow : null;
        SlaBreachedAtUtc = null;
    }

    public void MarkSlaBreached(DateTimeOffset nowUtc) => SlaBreachedAtUtc = nowUtc;

    /// <summary>How long the work is expected to take, in minutes (null = not estimated).</summary>
    public int? EstimatedMinutes { get; private set; }

    public void SetEstimate(int? minutes) => EstimatedMinutes = minutes;

    /// <summary>A free-text blocker ("waiting for the supplier"); null when nothing blocks the task.</summary>
    public string? BlockedReason { get; private set; }

    public void SetBlockedReason(string? reason) => BlockedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();

    /// <summary>Where the task came from ("Request", "ChatMessage") and the id of that thing: a task made from something keeps it.</summary>
    public string? SourceType { get; private set; }
    public Guid? SourceId { get; private set; }

    public void SetSource(string sourceType, Guid sourceId)
    {
        SourceType = sourceType;
        SourceId = sourceId;
    }

    // --- Review (phase 4): "submit for review", decided through the approval backend when one is installed ---

    public NexusCore.Application.Approvals.ApprovalStatus ReviewStatus { get; private set; }
    public DateTimeOffset? ReviewSubmittedAtUtc { get; private set; }
    public Guid? ReviewSubmittedByUserId { get; private set; }
    public DateTimeOffset? ReviewDecidedAtUtc { get; private set; }
    public Guid? ReviewDecidedByUserId { get; private set; }

    /// <summary>The submitter's note while pending; the reviewer's note once decided.</summary>
    public string? ReviewComment { get; private set; }

    public bool IsInReview => ReviewStatus == NexusCore.Application.Approvals.ApprovalStatus.PendingApproval;

    public void SubmitForReview(Guid? byUserId, string? comment, DateTimeOffset nowUtc)
    {
        ReviewStatus = NexusCore.Application.Approvals.ApprovalStatus.PendingApproval;
        ReviewSubmittedAtUtc = nowUtc;
        ReviewSubmittedByUserId = byUserId;
        ReviewDecidedAtUtc = null;
        ReviewDecidedByUserId = null;
        ReviewComment = comment;
    }

    /// <summary>Approved: the task is done - unless <paramref name="complete"/> is false (something the task waits for
    /// is still open), when the approval is kept and the task stays where it is.</summary>
    public void ApproveReview(Guid? byUserId, string? comment, DateTimeOffset nowUtc, bool complete = true)
    {
        ReviewStatus = NexusCore.Application.Approvals.ApprovalStatus.Approved;
        ReviewDecidedAtUtc = nowUtc;
        ReviewDecidedByUserId = byUserId;
        ReviewComment = comment;
        if (complete)
        {
            ChangeStatus(TaskItemStatus.Completed, nowUtc);
        }
    }

    /// <summary>Rejected: back to work (بازکاری); it can be submitted again.</summary>
    /// <param name="backTo">Where the task goes: in progress, or not started when the person's in-progress limit is full.</param>
    public void RejectReview(Guid? byUserId, string? comment, DateTimeOffset nowUtc, TaskItemStatus backTo = TaskItemStatus.InProgress)
    {
        ReviewStatus = NexusCore.Application.Approvals.ApprovalStatus.Rejected;
        ReviewDecidedAtUtc = nowUtc;
        ReviewDecidedByUserId = byUserId;
        ReviewComment = comment;
        ChangeStatus(backTo, nowUtc);
    }

    /// <summary>The label goes; the task keeps its built-in status.</summary>
    public void ClearCustomStatus() => CustomStatusId = null;

    /// <summary>The organization-defined kind of work (<see cref="WorkTypeDefinition"/>), if any.</summary>
    public Guid? WorkTypeId { get; private set; }

    public void SetWorkType(Guid? workTypeId) => WorkTypeId = workTypeId;

    /// <summary>Hands the task to a team (user group) without changing who is responsible.</summary>
    public void SetAssignedGroup(Guid? groupId) => AssignedUserGroupId = groupId;

    /// <summary>When the overdue rules ran for this task (once per due date; moving the date re-arms it).</summary>
    public DateTimeOffset? OverdueRulesRanAtUtc { get; private set; }

    public void MarkOverdueRulesRan(DateTimeOffset nowUtc) => OverdueRulesRanAtUtc = nowUtc;

    public void ChangeCustomStatus(TaskStatusDefinition definition, DateTimeOffset nowUtc)
    {
        ChangeStatus(definition.Category, nowUtc);
        CustomStatusId = definition.Id;
    }

    public void SetPriority(TaskPriority priority) => Priority = priority;

    /// <summary>Paused and pending tasks are held: their SLA clock stops and they are not overdue.</summary>
    public static bool IsHeldStatus(TaskItemStatus status) => status is TaskItemStatus.Paused or TaskItemStatus.Pending;

    public void ChangeStatus(TaskItemStatus status, DateTimeOffset nowUtc)
    {
        // The SLA clock stops while the task is paused and runs on again afterwards.
        if (SlaDueAtUtc is not null)
        {
            if (IsHeldStatus(status) && SlaPausedAtUtc is null)
            {
                SlaPausedAtUtc = nowUtc;
            }
            else if (!IsHeldStatus(status) && SlaPausedAtUtc is { } pausedAt)
            {
                SlaDueAtUtc += nowUtc - pausedAt;
                SlaPausedAtUtc = null;
            }
        }

        Status = status;
        CustomStatusId = null;
        ActualCompletionDateUtc = status == TaskItemStatus.Completed
            ? ActualCompletionDateUtc ?? nowUtc
            : null;
    }

    /// <summary>
    /// Promoting a plain task to a project is only valid once it has a subtask, which the
    /// service checks before calling this. Demoting to a plain task is always allowed.
    /// </summary>
    public void SetIsProject(bool isProject) => IsProject = isProject;

    public SubTask AddSubTask(Guid id, string title, SubTaskImportance importance, int sortOrder)
    {
        var subTask = new SubTask(id, TenantId, Id, title, importance, sortOrder);
        _subTasks.Add(subTask);
        return subTask;
    }

    /// <summary>
    /// Sets the task's access list: exactly these users may see and work on it, besides its
    /// owner and the responsible people, who always keep access.
    /// </summary>
    public void AssignUsers(IEnumerable<Guid> userIds)
    {
        var ids = userIds.Where(id => id != Guid.Empty).Distinct().ToList();
        _assignees.RemoveAll(a => !a.IsResponsible && !a.IsActing && !ids.Contains(a.UserId));
        foreach (var userId in ids.Where(id => _assignees.All(a => a.UserId != id)))
        {
            _assignees.Add(new TaskAssignee(Guid.NewGuid(), Id, userId));
        }
    }

    /// <summary>Announces that this task, past due and not done, just changed status (see <see cref="TaskItemOverdueStatusChanged"/>).</summary>
    public void RaiseOverdueStatusChanged(TaskItemStatus previous, Guid? changedByUserId) =>
        RaiseDomainEvent(new TaskItemOverdueStatusChanged(Id, TenantId, changedByUserId, previous, Status));

    public void AttachRecurrence(RepetitiveTask recurrence) => Recurrence = recurrence;

    public void ClearRecurrence() => Recurrence = null;

    /// <summary>
    /// Announces that this task's recurrence schedule has come due. Called by the scheduler
    /// after it has already claimed the occurrence, so the event only ever describes work
    /// that is committed.
    /// </summary>
    public void RaiseRecurrenceDue(Guid repetitiveTaskId, DateTimeOffset dueAtUtc) =>
        RaiseDomainEvent(new RepetitiveTaskDue(repetitiveTaskId, Id, TenantId, dueAtUtc));
}
