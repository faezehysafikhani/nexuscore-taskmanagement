using Nexus.TaskManagement.Application.Dtos;
using Nexus.TaskManagement.Domain;
using NexusCore.Application.Common;
using NexusCore.Application.Files;
using NexusCore.Application.Identity.Interfaces;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.TaskManagement.Application;

public sealed class TaskService(
    ITaskRepository repository,
    ITagRepository tagRepository,
    ITaskStatusRepository statusRepository,
    ITaskPlanningRepository planning,
    ITaskAutomation? automation,
    IWebhookPublisher? webhooks,
    ITaskManagementUnitOfWork unitOfWork,
    ICurrentUserContext currentUser,
    ITaskActivityService activity,
    IFileStorage fileStorage,
    ITaskAccessScope access,
    ITaskNoticePublisher notices,
    IWorkAssignmentScope assignmentScope,
    ITaskPosts taskPosts,
    IUserReachScope reachScope,
    IRecurrenceCalculator calendar,
    ISchedulingDayPolicy? schedulingDays = null,
    ITaskSplitProgress? splitProgress = null,
    NexusCore.Application.Editions.IEditionFeatures? features = null) : ITaskService, ITaskAssembler
{
    /// <summary>
    /// Seeing a task (owner, assignee, collaborator, team) lets a user work on it; changing what
    /// the task is - details, priority, assignment, schedule - or deleting it is for its owner
    /// and for Tasks.ManageAll holders. Same rule as the task screen.
    /// </summary>
    internal static Error NotTaskOwner() =>
        Error.Forbidden("Only the owner of this task, or a user who manages all tasks, can do this.");

    private Task PublishAsync(string eventType, TaskItem task, CancellationToken cancellationToken, TaskItemStatus? previous = null) =>
        webhooks is null
            ? Task.CompletedTask
            : webhooks.PublishAsync(task.TenantId, eventType, new
            {
                taskId = task.Id, title = task.Title, status = task.Status, previousStatus = previous, priority = task.Priority,
                dueDate = task.DueDate, isProject = task.IsProject, assignedUserId = task.AssignedUserId, ownerUserId = task.OwnerUserId,
                actorUserId = currentUser.UserId
            }, cancellationToken);

    private bool CanChangeStatus(TaskItem task) =>
        access.CanManage(task)
        || (task.AllowAssigneeStatusUpdate
            && currentUser.UserId is { } actor
            && task.IsResponsible(actor));

    public async Task<Result<PagedResult<TaskListItemDto>>> ListAsync(
        ListTasksRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure<PagedResult<TaskListItemDto>>(Error.Unauthorized());
        }

        var normalized = request with
        {
            TenantId = currentUser.TenantId.Value,
            PageNumber = Math.Max(1, request.PageNumber),
            PageSize = Math.Clamp(request.PageSize, 1, 200)
        };

        var page = await repository.ListAsync(normalized, cancellationToken);

        var userIds = page.Items
            .Where(t => t.AssignedUserId.HasValue)
            .Select(t => t.AssignedUserId!.Value)
            .Distinct()
            .ToList();
        var groupIds = page.Items
            .Where(t => t.AssignedUserGroupId.HasValue)
            .Select(t => t.AssignedUserGroupId!.Value)
            .Distinct()
            .ToList();

        var users = await repository.GetUserSummariesAsync(userIds, cancellationToken);
        var groups = await repository.GetUserGroupSummariesAsync(groupIds, cancellationToken);

        var items = page.Items.Select(task => new TaskListItemDto(
            task.Id,
            task.Title,
            task.IsProject,
            task.Recurrence is not null,
            task.Status,
            task.Priority,
            task.DueDate,
            Lookup(users, task.AssignedUserId),
            Lookup(groups, task.AssignedUserGroupId),
            task.SubTasks.Count,
            task.SubTasks.Count(s => s.IsCompleted),
            task.Tags.Where(t => t.Tag is not null).Select(t => ToDto(t.Tag!)).ToList(),
            task.CreatedAtUtc,
            task.ModifiedAtUtc,
            task.DueTime,
            task.ArchivedAtUtc,
            task.CustomStatusId,
            task.ReviewStatus,
            task.SlaDueAtUtc,
            task.SlaBreachedAtUtc)).ToList();

        return Result.Success(new PagedResult<TaskListItemDto>(
            items, page.PageNumber, page.PageSize, page.TotalCount));
    }

    /// <summary>
    /// A page of tasks as the board and the other lists show them (TaskBoardPageDto) - not their comments and history,
    /// which the task screen asks for when a task is opened, nor what only the task form and the project screen show.
    /// </summary>
    public async Task<Result<TaskBoardPageDto>> ListBoardAsync(
        ListTasksRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure<TaskBoardPageDto>(Error.Unauthorized());
        }

        var normalized = request with
        {
            TenantId = currentUser.TenantId.Value,
            PageNumber = Math.Max(1, request.PageNumber),
            PageSize = Math.Clamp(request.PageSize, 1, 200)
        };

        var page = await repository.ListWithDetailsAsync(normalized, includeTotal: normalized.PageNumber == 1, cancellationToken);
        var (items, accessLists) = await ToBoardDtosAsync(page.Items, cancellationToken);

        return Result.Success(new TaskBoardPageDto(items, accessLists, page.PageNumber, page.PageSize, page.TotalCount));
    }

    /// <summary>
    /// Board DTOs: only the names the lists show (owner, responsible people, stand-ins, subtask people, team) are read,
    /// once for the whole page. Each distinct access list goes once (AccessLists) and the tasks point at it - a team's
    /// tasks all carry the same one. Of the posts a task is given to, only the ones the signed-in user holds are sent
    /// (all of them when that is not known) - for «نمایش بر اساس پست», which compares with the user's own posts only.
    /// </summary>
    private async Task<(IReadOnlyList<TaskBoardItemDto> Items, IReadOnlyList<IReadOnlyList<Guid>> AccessLists)> ToBoardDtosAsync(
        IReadOnlyList<TaskItem> tasks, CancellationToken cancellationToken)
    {
        if (tasks.Count == 0)
        {
            return (Array.Empty<TaskBoardItemDto>(), Array.Empty<IReadOnlyList<Guid>>());
        }

        var tenantId = tasks[0].TenantId;
        var taskIds = tasks.Select(t => t.Id).ToList();

        var postIdsByTask = new Dictionary<Guid, List<Guid>>();
        IReadOnlyCollection<Guid>? heldByMe = null;
        if (taskPosts.Enabled)
        {
            // One query on the task-post rows and one on the user's appointments; never the whole chart.
            var postsOf = await taskPosts.GetTaskPostsAsync(tenantId, taskIds, cancellationToken);
            foreach (var (taskId, set) in postsOf)
            {
                var ids = set.ResponsiblePostIds.Concat(set.AccessPostIds).ToList();
                if (set.OwnerPostId is { } ownerPost) ids.Add(ownerPost);
                postIdsByTask[taskId] = ids.Distinct().ToList();
            }

            if (postIdsByTask.Count > 0 && currentUser.UserId is { } me)
            {
                heldByMe = await taskPosts.GetHeldPostIdsAsync(tenantId, me, cancellationToken);
            }
        }

        var userIds = new List<Guid>();
        foreach (var task in tasks)
        {
            if (task.OwnerUserId is { } owner) userIds.Add(owner);
            userIds.AddRange(task.ResponsibleUserIds);
            userIds.AddRange(task.Assignees.Where(a => a.IsActing).Select(a => a.UserId));
            userIds.AddRange(task.SubTasks.SelectMany(s => s.Assignees.Select(a => a.UserId)));
        }

        var users = await repository.GetUserSummariesAsync(userIds.Distinct().ToList(), cancellationToken);
        var groupIds = tasks.Where(t => t.AssignedUserGroupId.HasValue).Select(t => t.AssignedUserGroupId!.Value).Distinct().ToList();
        var groups = groupIds.Count > 0
            ? await repository.GetUserGroupSummariesAsync(groupIds, cancellationToken)
            : new Dictionary<Guid, UserGroupSummaryDto>();

        var readable = tasks.Where(CanReadConversation).Select(t => t.Id).ToList();
        var commentCounts = readable.Count > 0
            ? await repository.CountCommentsAsync(tenantId, readable, cancellationToken)
            : new Dictionary<Guid, int>();

        BoardPersonDto? Person(Guid? id) =>
            id is { } key && users.TryGetValue(key, out var u) ? new BoardPersonDto(u.Id, u.DisplayName) : null;

        // The same access list (as a set) is sent once; tasks name it by its index.
        var accessLists = new List<IReadOnlyList<Guid>>();
        var accessIndex = new Dictionary<string, int>();
        int AccessListOf(TaskItem task)
        {
            var ids = task.Assignees.Where(a => !a.IsActing).Select(a => a.UserId).Distinct().OrderBy(id => id).ToList();
            var key = string.Join(',', ids);
            if (!accessIndex.TryGetValue(key, out var index))
            {
                index = accessLists.Count;
                accessLists.Add(ids);
                accessIndex[key] = index;
            }

            return index;
        }

        var items = tasks.Select(task =>
        {
            var postIds = postIdsByTask.TryGetValue(task.Id, out var found) ? found : [];
            return new TaskBoardItemDto(
                task.Id,
                task.Title,
                task.Description,
                task.IsProject,
                task.Recurrence is not null,
                task.Status,
                task.Priority,
                task.DueDate,
                task.DueTime,
                task.ActualCompletionDateUtc,
                Person(task.OwnerUserId),
                Lookup(groups, task.AssignedUserGroupId),
                task.ResponsibleUserIds.Select(id => Person(id)).Where(p => p is not null).Select(p => p!).ToList(),
                AccessListOf(task),
                task.Assignees
                    .Where(a => a.IsActing && users.ContainsKey(a.UserId))
                    .Select(a => new TaskStandInDto(a.UserId, users[a.UserId].DisplayName, a.ActingNote))
                    .ToList(),
                task.AllowAssigneeStatusUpdate,
                task.SubTasks.OrderBy(s => s.SortOrder).Select(s => ToDto(s, users)).ToList(),
                task.Tags.Where(t => t.Tag is not null).Select(t => t.Tag!.Name).ToList(),
                task.Files.Select(ToDto).ToList(),
                task.Recurrence is null ? null : ToDto(task.Recurrence),
                postIds.Count > 0,
                heldByMe is null ? postIds : postIds.Where(heldByMe.Contains).ToList(),
                task.ParentTaskId,
                commentCounts.TryGetValue(task.Id, out var commentCount) ? commentCount : 0,
                task.CreatedAtUtc,
                task.ModifiedAtUtc,
                task.ArchivedAtUtc,
                task.CustomStatusId,
                task.ReviewStatus,
                task.BlockedReason,
                task.SlaDueAtUtc,
                task.SlaBreachedAtUtc,
                task.SplitAtUtc,
                task.SplitFromTaskId);
        }).ToList();

        return (items, accessLists);
    }

    public async Task<Result<TaskDto>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure<TaskDto>(Error.Unauthorized());
        }

        var task = await repository.GetByIdAsync(currentUser.TenantId.Value, id, cancellationToken);
        return task is null
            ? Result.Failure<TaskDto>(Error.NotFound("Task not found."))
            : Result.Success(await ToDtoAsync(task, cancellationToken));
    }

    public async Task<Result<TaskDto>> CreateAsync(CreateTaskRequest request, CancellationToken cancellationToken)
    {
        var prepared = await PrepareCreateAsync(request, cancellationToken);
        if (prepared.IsFailure)
        {
            return Result.Failure<TaskDto>(prepared.Error);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await FinishCreateAsync(prepared.Value, cancellationToken);

        var created = await repository.GetByIdAsync(prepared.Value.Task.TenantId, prepared.Value.Task.Id, cancellationToken);
        return Result.Success(await ToDtoAsync(created!, cancellationToken));
    }

    private async Task<Result<PreparedTask>> PrepareCreateAsync(CreateTaskRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure<PreparedTask>(Error.Unauthorized());
        }

        var tenantId = currentUser.TenantId.Value;

        var schedulingDecision = (schedulingDays ?? new AllowAllSchedulingDays()).Check(request.DueDate);
        if (!schedulingDecision.IsAllowed)
            return Result.Failure<PreparedTask>(Error.Validation(schedulingDecision.Reason!));

        if (request.IsProject && (request.SubTasks is null || request.SubTasks.Count == 0))
        {
            return Result.Failure<PreparedTask>(Error.Validation("A project must have at least one subtask."));
        }

        if (request.IsProject && request.Recurrence is not null)
        {
            return Result.Failure<PreparedTask>(Error.Validation("A task is either a project or recurring, not both."));
        }

        // Given to posts: their holders are the people.
        var plan = await PlanPostsAsync(
            tenantId, null, request.ResponsiblePostIds, request.AccessPostIds,
            request.ResponsibleUserIds, request.AssignedUserId, request.AssigneeUserIds, cancellationToken);
        if (plan.IsFailure)
        {
            return Result.Failure<PreparedTask>(plan.Error);
        }

        if (plan.Value is { } createPlan)
        {
            request = request with { ResponsibleUserIds = createPlan.ResponsibleUsers, AssignedUserId = null, AssigneeUserIds = createPlan.AccessUsers };
        }

        var referenceCheck = await ValidateReferencesAsync(
            tenantId, null, request.AssignedUserGroupId, request.AssigneeUserIds, cancellationToken);
        if (referenceCheck.IsFailure)
        {
            return Result.Failure<PreparedTask>(referenceCheck.Error);
        }

        var responsible = FinalResponsible(null, request.ResponsibleUserIds, request.AssignedUserId);
        if (responsible.Count == 0)
        {
            return Result.Failure<PreparedTask>(Error.Validation("Choose who is responsible for the task."));
        }

        var peopleCheck = await ValidateNewPeopleAsync(tenantId, null, responsible, request.AssigneeUserIds, cancellationToken);
        if (peopleCheck.IsFailure)
        {
            return Result.Failure<PreparedTask>(peopleCheck.Error);
        }

        var subTaskAssigneeIds = (request.SubTasks ?? []).SelectMany(s => s.AssigneeUserIds ?? []).Distinct().ToList();
        var subTaskPeopleCheck = await ValidateSubTaskAssigneesAsync(tenantId, subTaskAssigneeIds, cancellationToken);
        if (subTaskPeopleCheck.IsFailure)
        {
            return Result.Failure<PreparedTask>(subTaskPeopleCheck.Error);
        }

        var task = new TaskItem(
            Guid.NewGuid(), tenantId, request.Title, request.DueDate, request.Priority,
            request.IsProject, currentUser.UserId, request.Description);

        if (request.ParentTaskId is { } parentTaskId)
        {
            if (await repository.GetByIdAsync(tenantId, parentTaskId, cancellationToken) is null)
            {
                return Result.Failure<PreparedTask>(Error.Validation("The parent task was not found."));
            }

            task.SetParentTask(parentTaskId);
        }

        task.SetResponsibleUsers(responsible);
        task.UpdateDetails(
            request.Title, request.Description, request.DueDate, request.Priority,
            task.AssignedUserId, request.AssignedUserGroupId, request.AllowAssigneeStatusUpdate);
        task.SetDueTime(request.DueTime);

        task.UpdateCharter(
            request.CharterDescription, request.CharterProjectManager,
            request.CharterStartDate, request.CharterEndDate);
        task.SetCharterTimes(request.CharterStartTime, request.CharterEndTime);

        if (request.AssigneeUserIds is { Count: > 0 })
        {
            task.AssignUsers(request.AssigneeUserIds);
        }

        foreach (var (input, index) in (request.SubTasks ?? []).Select((s, i) => (s, i)))
        {
            var subTask = task.AddSubTask(
                Guid.NewGuid(), input.Title, input.Importance,
                input.SortOrder == 0 ? index : input.SortOrder);
            subTask.UpdateDetails(input.Title, input.Importance, input.StartDate, input.EndDate, subTask.SortOrder);
            subTask.SetTimes(input.StartTime, input.EndTime);
            subTask.MarkGeneratedOccurrence(input.IsGeneratedOccurrence);
            subTask.SetAssignees(input.AssigneeUserIds ?? []);
        }

        if (request.Recurrence is { } recurrence)
        {
            var schedule = new RepetitiveTask(
                Guid.NewGuid(), tenantId, task.Id, recurrence.Frequency, recurrence.StartDate);
            ApplyRecurrence(schedule, recurrence);
            task.AttachRecurrence(schedule);
        }

        await repository.AddAsync(task, cancellationToken);

        if (request.Tags is { Count: > 0 })
        {
            await ApplyTagsAsync(tenantId, task.Id, request.Tags, cancellationToken);
        }

        return Result.Success(new PreparedTask(task, plan.Value));
    }

    /// <summary>What a new task still needs once it is saved: its posts (where tasks are given to posts) and its first history line.</summary>
    private async Task FinishCreateAsync(PreparedTask prepared, CancellationToken cancellationToken)
    {
        var task = prepared.Task;
        var tenantId = task.TenantId;
        if (prepared.Plan is { } createdPlan)
        {
            var ownerPost = currentUser.UserId is { } creator
                && (await taskPosts.GetMainPostsAsync(tenantId, [creator], cancellationToken)).TryGetValue(creator, out var creatorPost)
                    ? creatorPost
                    : (Guid?)null;
            await taskPosts.SetTaskPostsAsync(tenantId, task.Id, ownerPost, createdPlan.Responsible, createdPlan.Access ?? [], cancellationToken);
        }

        await activity.RecordAsync(task.Id, "Task created", task.Title, cancellationToken);
        if (automation is not null)
        {
            await automation.RunAsync(AutomationTrigger.TaskCreated, task, cancellationToken);
        }

        await PublishAsync(WebhookEvents.TaskCreated, task, cancellationToken);
    }

    Task<Result<PreparedTask>> ITaskAssembler.PrepareAsync(CreateTaskRequest request, CancellationToken cancellationToken) =>
        PrepareCreateAsync(request, cancellationToken);

    Task ITaskAssembler.FinishAsync(PreparedTask prepared, CancellationToken cancellationToken) =>
        FinishCreateAsync(prepared, cancellationToken);

    public async Task<Result<TaskDto>> UpdateAsync(Guid id, UpdateTaskRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure<TaskDto>(Error.Unauthorized());
        }

        var tenantId = currentUser.TenantId.Value;
        var task = await repository.GetByIdAsync(tenantId, id, cancellationToken);
        if (task is null)
        {
            return Result.Failure<TaskDto>(Error.NotFound("Task not found."));
        }

        if (TaskSplitLock.Check(task) is { } splitLock)
        {
            return Result.Failure<TaskDto>(splitLock);
        }

        if (!access.CanManage(task))
        {
            return Result.Failure<TaskDto>(NotTaskOwner());
        }

        // The client read the task at some version; if someone saved since, this edit would overwrite their work.
        if (IsStale(request.RowVersion, task))
        {
            return Result.Failure<TaskDto>(ChangedByOthers());
        }

        if (request.DueDate != task.DueDate)
        {
            var schedulingDecision = (schedulingDays ?? new AllowAllSchedulingDays()).Check(request.DueDate);
            if (!schedulingDecision.IsAllowed)
                return Result.Failure<TaskDto>(Error.Validation(schedulingDecision.Reason!));
        }

        var plan = await PlanPostsAsync(
            tenantId, task, request.ResponsiblePostIds, request.AccessPostIds,
            request.ResponsibleUserIds, request.AssignedUserId, request.AssigneeUserIds, cancellationToken);
        if (plan.IsFailure)
        {
            return Result.Failure<TaskDto>(plan.Error);
        }

        if (plan.Value is { } updatePlan)
        {
            request = request with
            {
                ResponsibleUserIds = updatePlan.ResponsibleUsers,
                AssignedUserId = null,
                AssigneeUserIds = updatePlan.AccessUsers ?? request.AssigneeUserIds,
            };
        }

        var referenceCheck = await ValidateReferencesAsync(
            tenantId, null, request.AssignedUserGroupId, request.AssigneeUserIds, cancellationToken);
        if (referenceCheck.IsFailure)
        {
            return Result.Failure<TaskDto>(referenceCheck.Error);
        }

        var responsible = FinalResponsible(task, request.ResponsibleUserIds, request.AssignedUserId);
        var peopleCheck = await ValidateNewPeopleAsync(tenantId, task, responsible, request.AssigneeUserIds, cancellationToken);
        if (peopleCheck.IsFailure)
        {
            return Result.Failure<TaskDto>(peopleCheck.Error);
        }

        if (request.IsProject is true && !task.IsProject)
        {
            var subTaskCount = await repository.CountSubTasksAsync(tenantId, id, cancellationToken);
            if (subTaskCount == 0)
            {
                return Result.Failure<TaskDto>(
                    Error.Validation("Add at least one subtask before turning this task into a project."));
            }
        }

        var (previousResponsible, previousDueDate, previousDueTime) = (task.ResponsibleUserIds, task.DueDate, task.DueTime);
        var previousPeople = TaskPeople.Of(task);
        task.SetResponsibleUsers(responsible);
        task.UpdateDetails(
            request.Title, request.Description, request.DueDate, request.Priority,
            task.AssignedUserId, request.AssignedUserGroupId, request.AllowAssigneeStatusUpdate);
        task.SetDueTime(request.DueTime);
        task.RecordAssignmentAndDueChanges(previousResponsible, previousDueDate, previousDueTime, currentUser.UserId);

        task.UpdateCharter(
            request.CharterDescription, request.CharterProjectManager,
            request.CharterStartDate, request.CharterEndDate);
        task.SetCharterTimes(request.CharterStartTime, request.CharterEndTime);

        if (request.IsProject is { } isProject)
        {
            task.SetIsProject(isProject);
        }

        if (request.AssigneeUserIds is not null)
        {
            task.AssignUsers(request.AssigneeUserIds);
        }

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (TaskConcurrencyException)
        {
            return Result.Failure<TaskDto>(ChangedByOthers());
        }

        if (plan.Value is { } updatedPlan)
        {
            await taskPosts.SetTaskPostsAsync(tenantId, id, null, updatedPlan.Responsible, updatedPlan.Access, cancellationToken);
        }

        await activity.RecordAsync(id, "Task updated", task.Title, cancellationToken);
        await PublishPeopleChangesAsync(task, previousResponsible, previousPeople, cancellationToken);

        var updated = await repository.GetByIdAsync(tenantId, id, cancellationToken);
        return Result.Success(await ToDtoAsync(updated!, cancellationToken));
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure(Error.Unauthorized());
        }

        var task = await repository.GetByIdAsync(currentUser.TenantId.Value, id, cancellationToken);
        if (task is null && await repository.GetArchivedAsync(currentUser.TenantId.Value, id, cancellationToken) is { } archived)
        {
            // An archived task can be deleted for good: it is brought back first (so everything under it is reachable
            // to be removed with it) and then goes through the same steps as any other.
            if (!access.CanManage(archived))
            {
                return Result.Failure(NotTaskOwner());
            }

            archived.Restore();
            await unitOfWork.SaveChangesAsync(cancellationToken);
            task = await repository.GetByIdAsync(currentUser.TenantId.Value, id, cancellationToken);
        }

        if (task is null)
        {
            return Result.Failure(Error.NotFound("Task not found."));
        }

        if (TaskSplitLock.Check(task) is { } splitLock)
        {
            return Result.Failure(splitLock);
        }

        if (!access.CanManage(task))
        {
            return Result.Failure(NotTaskOwner());
        }

        // Taken before the task is gone: after it, nobody can be found to tell.
        var people = TaskPeople.Of(task).Where(userId => userId != currentUser.UserId).ToList();
        var storedFiles = await repository.ClearLinksForTaskAsync(id, cancellationToken);
        repository.Remove(task);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await DeleteStoredFilesAsync(storedFiles, cancellationToken);
        if (splitProgress is not null)
        {
            // A deleted part no longer holds its split task back.
            await splitProgress.OnStatusChangedAsync(task, cancellationToken);
        }

        await activity.RecordAsync(id, "Task deleted", task.Title, cancellationToken);
        if (people.Count > 0)
        {
            await notices.PublishAsync(
                new TaskNotice(task.TenantId, id, task.Title, currentUser.UserId, TaskNoticeKind.Deleted, "Task deleted", null, people),
                cancellationToken);
        }

        return Result.Success();
    }

    private static bool IsStale(string? clientVersion, TaskItem task) =>
        !string.IsNullOrEmpty(clientVersion)
        && !string.Equals(clientVersion, task.RowVersion is { Length: > 0 } v ? Convert.ToBase64String(v) : null, StringComparison.Ordinal);

    private static Error ChangedByOthers() =>
        Error.Conflict("The task was changed by someone else while you were editing it. Reload it and apply your change again.");

    public async Task<Result<TaskDto>> ArchiveAsync(Guid id, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure<TaskDto>(Error.Unauthorized());
        }

        var tenantId = currentUser.TenantId.Value;
        var task = await repository.GetByIdAsync(tenantId, id, cancellationToken);
        if (task is null)
        {
            return Result.Failure<TaskDto>(Error.NotFound("Task not found."));
        }

        if (!access.CanManage(task))
        {
            return Result.Failure<TaskDto>(NotTaskOwner());
        }

        var dto = await ToDtoAsync(task, cancellationToken);
        task.Archive(currentUser.UserId, DateTimeOffset.UtcNow);
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (TaskConcurrencyException)
        {
            return Result.Failure<TaskDto>(ChangedByOthers());
        }

        await activity.RecordAsync(id, "Task archived", task.Title, cancellationToken);
        await PublishAsync(WebhookEvents.TaskArchived, task, cancellationToken);
        return Result.Success(dto with { ArchivedAtUtc = task.ArchivedAtUtc });
    }

    public async Task<Result<TaskDto>> RestoreAsync(Guid id, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure<TaskDto>(Error.Unauthorized());
        }

        var tenantId = currentUser.TenantId.Value;
        var task = await repository.GetArchivedAsync(tenantId, id, cancellationToken);
        if (task is null)
        {
            return Result.Failure<TaskDto>(Error.NotFound("Archived task not found."));
        }

        if (!access.CanManage(task))
        {
            return Result.Failure<TaskDto>(NotTaskOwner());
        }

        task.Restore();
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (TaskConcurrencyException)
        {
            return Result.Failure<TaskDto>(ChangedByOthers());
        }

        await activity.RecordAsync(id, "Task restored", task.Title, cancellationToken);
        var restored = await repository.GetByIdAsync(tenantId, id, cancellationToken);
        return Result.Success(await ToDtoAsync(restored ?? task, cancellationToken));
    }

    /// <summary>The moment a task is due: its time on its date, or the end of that day when it has no time.</summary>
    private DateTimeOffset DueMoment(TaskItem task) => task.DueTime is { } time
        ? calendar.FromLocal(task.DueDate, time)
        : calendar.FromLocal(task.DueDate.AddDays(1), TimeOnly.MinValue);

    public async Task<Result<TaskDto>> ChangeStatusAsync(
        Guid id, ChangeTaskStatusRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure<TaskDto>(Error.Unauthorized());
        }

        var tenantId = currentUser.TenantId.Value;
        var task = await repository.GetByIdAsync(tenantId, id, cancellationToken);
        if (task is null)
        {
            return Result.Failure<TaskDto>(Error.NotFound("Task not found."));
        }

        if (TaskSplitLock.Check(task) is { } splitLock)
        {
            return Result.Failure<TaskDto>(splitLock);
        }

        if (!CanChangeStatus(task))
        {
            return Result.Failure<TaskDto>(
                Error.Forbidden("Only the task owner, a task manager, or the assigned user when status updates are allowed can change the status."));
        }

        TaskStatusDefinition? custom = null;
        if (request.CustomStatusId is { } customId)
        {
            custom = await statusRepository.GetByIdAsync(tenantId, customId, cancellationToken);
            if (custom is null || !custom.IsActive)
            {
                return Result.Failure<TaskDto>(Error.Validation("Unknown or inactive status."));
            }
        }
        else if (request.Status is null)
        {
            return Result.Failure<TaskDto>(Error.Validation("Send either Status or CustomStatusId."));
        }

        var newStatus = custom?.Category ?? request.Status!.Value;
        if (task.IsInReview && newStatus == TaskItemStatus.Completed)
        {
            return Result.Failure<TaskDto>(Error.Conflict("This task is waiting for review; it is completed when the review approves it."));
        }

        if (newStatus == TaskItemStatus.Pending && !PendingStatus.Enabled(features))
        {
            return Result.Failure<TaskDto>(Error.Validation("The pending status is not available."));
        }

        var refusal = await TaskPlanningRules.CheckAsync(planning, task, newStatus, currentUser.UserId, cancellationToken);
        if (refusal is not null)
        {
            return Result.Failure<TaskDto>(Error.Conflict(refusal));
        }

        var previous = task.Status;
        // Leaving the pending status ends the blocker it stood for.
        if (previous == TaskItemStatus.Pending && newStatus != TaskItemStatus.Pending)
        {
            task.SetBlockedReason(null);
        }

        // Past due and not done (finished and paused tasks are not "overdue"): whoever cares about
        // it is told when its status changes.
        var wasOverdue = task.Recurrence is null
            && previous is TaskItemStatus.Todo or TaskItemStatus.InProgress
            && DateTimeOffset.UtcNow >= DueMoment(task);
        if (custom is not null)
        {
            task.ChangeCustomStatus(custom, DateTimeOffset.UtcNow);
        }
        else
        {
            task.ChangeStatus(newStatus, DateTimeOffset.UtcNow);
        }

        if (wasOverdue && newStatus != previous)
        {
            task.RaiseOverdueStatusChanged(previous, currentUser.UserId);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        if (splitProgress is not null)
        {
            await splitProgress.OnStatusChangedAsync(task, cancellationToken);
        }

        // A past-due task's change is told in full by its own notification (TaskItemOverdueStatusChanged)
        // to its creator and those responsible; the short "Status changed" one would only repeat it
        // for them. Everybody else of the task still gets it.
        var toldInFull = wasOverdue && newStatus != previous
            ? TaskPeople.OverdueChangeRecipients(task, currentUser.UserId)
            : null;
        await activity.RecordAsync(id, "Status changed", custom is null ? $"{previous} -> {newStatus}" : $"{previous} -> {newStatus} ({custom.Name})", cancellationToken, toldInFull);
        if (automation is not null && newStatus != previous)
        {
            await automation.RunAsync(AutomationTrigger.StatusChanged, task, cancellationToken);
        }

        if (newStatus != previous)
        {
            await PublishAsync(WebhookEvents.TaskStatusChanged, task, cancellationToken, previous);
            if (newStatus == TaskItemStatus.Completed)
            {
                await PublishAsync(WebhookEvents.TaskCompleted, task, cancellationToken, previous);
            }
        }

        var updated = await repository.GetByIdAsync(tenantId, id, cancellationToken);
        return Result.Success(await ToDtoAsync(updated!, cancellationToken));
    }

    public async Task<Result<TaskDto>> ChangePriorityAsync(
        Guid id, ChangeTaskPriorityRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure<TaskDto>(Error.Unauthorized());
        }

        var tenantId = currentUser.TenantId.Value;
        var task = await repository.GetByIdAsync(tenantId, id, cancellationToken);
        if (task is null)
        {
            return Result.Failure<TaskDto>(Error.NotFound("Task not found."));
        }

        if (TaskSplitLock.Check(task) is { } splitLock)
        {
            return Result.Failure<TaskDto>(splitLock);
        }

        if (!access.CanManage(task))
        {
            return Result.Failure<TaskDto>(NotTaskOwner());
        }

        var previous = task.Priority;
        task.UpdateDetails(
            task.Title, task.Description, task.DueDate, request.Priority,
            task.AssignedUserId, task.AssignedUserGroupId, task.AllowAssigneeStatusUpdate);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await activity.RecordAsync(id, "Priority changed", $"{previous} -> {request.Priority}", cancellationToken);

        var updated = await repository.GetByIdAsync(tenantId, id, cancellationToken);
        return Result.Success(await ToDtoAsync(updated!, cancellationToken));
    }

    public async Task<Result<TaskDto>> AssignUserAsync(
        Guid id, AssignUserRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure<TaskDto>(Error.Unauthorized());
        }

        var tenantId = currentUser.TenantId.Value;
        var task = await repository.GetByIdAsync(tenantId, id, cancellationToken);
        if (task is null)
        {
            return Result.Failure<TaskDto>(Error.NotFound("Task not found."));
        }

        if (TaskSplitLock.Check(task) is { } splitLock)
        {
            return Result.Failure<TaskDto>(splitLock);
        }

        if (!access.CanManage(task))
        {
            return Result.Failure<TaskDto>(NotTaskOwner());
        }

        var plan = await PlanPostsAsync(
            tenantId, task, request.ResponsiblePostIds, request.AccessPostIds,
            request.ResponsibleUserIds, request.AssignedUserId, request.AssigneeUserIds, cancellationToken);
        if (plan.IsFailure)
        {
            return Result.Failure<TaskDto>(plan.Error);
        }

        if (plan.Value is { } assignPlan)
        {
            request = request with
            {
                ResponsibleUserIds = assignPlan.ResponsibleUsers,
                AssignedUserId = null,
                AssigneeUserIds = assignPlan.AccessUsers ?? request.AssigneeUserIds,
            };
        }

        var referenceCheck = await ValidateReferencesAsync(
            tenantId, null, null, request.AssigneeUserIds, cancellationToken);
        if (referenceCheck.IsFailure)
        {
            return Result.Failure<TaskDto>(referenceCheck.Error);
        }

        var responsible = FinalResponsible(task, request.ResponsibleUserIds, request.AssignedUserId);
        var peopleCheck = await ValidateNewPeopleAsync(tenantId, task, responsible, request.AssigneeUserIds, cancellationToken);
        if (peopleCheck.IsFailure)
        {
            return Result.Failure<TaskDto>(peopleCheck.Error);
        }

        var previousResponsible = task.ResponsibleUserIds;
        var previousPeople = TaskPeople.Of(task);
        task.SetResponsibleUsers(responsible);
        task.RecordAssignmentAndDueChanges(previousResponsible, task.DueDate, task.DueTime, currentUser.UserId);

        if (request.AssigneeUserIds is not null)
        {
            task.AssignUsers(request.AssigneeUserIds);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        if (plan.Value is { } assignedPlan)
        {
            await taskPosts.SetTaskPostsAsync(tenantId, id, null, assignedPlan.Responsible, assignedPlan.Access, cancellationToken);
        }

        // Names, not ids: this is read back as a human-facing activity/notification entry.
        var responsibleNames = await repository.GetUserSummariesAsync(task.ResponsibleUserIds, cancellationToken);
        var responsibleNamesText = string.Join("، ", task.ResponsibleUserIds
            .Select(userId => responsibleNames.TryGetValue(userId, out var user) ? user.DisplayName : null)
            .Where(name => !string.IsNullOrWhiteSpace(name)));
        await activity.RecordAsync(id, "Assignee changed", responsibleNamesText, cancellationToken);
        await PublishPeopleChangesAsync(task, previousResponsible, previousPeople, cancellationToken);

        var updated = await repository.GetByIdAsync(tenantId, id, cancellationToken);
        return Result.Success(await ToDtoAsync(updated!, cancellationToken));
    }

    public async Task<Result<TaskDto>> AssignUserGroupAsync(
        Guid id, AssignUserGroupRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure<TaskDto>(Error.Unauthorized());
        }

        var tenantId = currentUser.TenantId.Value;
        var task = await repository.GetByIdAsync(tenantId, id, cancellationToken);
        if (task is null)
        {
            return Result.Failure<TaskDto>(Error.NotFound("Task not found."));
        }

        if (TaskSplitLock.Check(task) is { } splitLock)
        {
            return Result.Failure<TaskDto>(splitLock);
        }

        if (!access.CanManage(task))
        {
            return Result.Failure<TaskDto>(NotTaskOwner());
        }

        var referenceCheck = await ValidateReferencesAsync(
            tenantId, null, request.AssignedUserGroupId, null, cancellationToken);
        if (referenceCheck.IsFailure)
        {
            return Result.Failure<TaskDto>(referenceCheck.Error);
        }

        task.UpdateDetails(
            task.Title, task.Description, task.DueDate, task.Priority,
            task.AssignedUserId, request.AssignedUserGroupId, task.AllowAssigneeStatusUpdate);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        // The team's name, not its id: this is read back as a human-facing activity/notification entry.
        string? teamName = null;
        if (request.AssignedUserGroupId is { } assignedGroupId)
        {
            var groups = await repository.GetUserGroupSummariesAsync([assignedGroupId], cancellationToken);
            teamName = groups.TryGetValue(assignedGroupId, out var group) ? group.Name : null;
        }

        await activity.RecordAsync(id, "Team changed", teamName, cancellationToken);

        var updated = await repository.GetByIdAsync(tenantId, id, cancellationToken);
        return Result.Success(await ToDtoAsync(updated!, cancellationToken));
    }

    // -----------------------------------------------------------------------
    // Subtasks
    // -----------------------------------------------------------------------

    public async Task<Result<SubTaskDto>> CreateSubTaskAsync(
        Guid taskId, CreateSubTaskRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure<SubTaskDto>(Error.Unauthorized());
        }

        var tenantId = currentUser.TenantId.Value;
        var task = await repository.GetForUpdateAsync(tenantId, taskId, cancellationToken);
        if (task is null)
        {
            return Result.Failure<SubTaskDto>(Error.NotFound("Task not found."));
        }

        if (TaskSplitLock.Check(task) is { } splitLock)
        {
            return Result.Failure<SubTaskDto>(splitLock);
        }

        if (!access.CanManage(task))
        {
            return Result.Failure<SubTaskDto>(NotTaskOwner());
        }

        var assigneeCheck = await ValidateSubTaskAssigneesAsync(tenantId, request.AssigneeUserIds ?? [], cancellationToken);
        if (assigneeCheck.IsFailure)
        {
            return Result.Failure<SubTaskDto>(assigneeCheck.Error);
        }

        var count = await repository.CountSubTasksAsync(tenantId, taskId, cancellationToken);
        var subTask = task.AddSubTask(
            Guid.NewGuid(), request.Title, request.Importance,
            request.SortOrder == 0 ? count : request.SortOrder);
        subTask.UpdateDetails(request.Title, request.Importance, request.StartDate, request.EndDate, subTask.SortOrder);
        subTask.SetTimes(request.StartTime, request.EndTime);
        subTask.MarkGeneratedOccurrence(request.IsGeneratedOccurrence);
        subTask.SetAssignees(request.AssigneeUserIds ?? []);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await activity.RecordAsync(taskId, "Subtask added", request.Title, cancellationToken);

        return Result.Success(await ToDtoAsync(subTask, cancellationToken));
    }

    public async Task<Result<SubTaskDto>> UpdateSubTaskAsync(
        Guid subTaskId, UpdateSubTaskRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure<SubTaskDto>(Error.Unauthorized());
        }

        var tenantId = currentUser.TenantId.Value;
        var subTask = await repository.GetSubTaskAsync(tenantId, subTaskId, cancellationToken);
        if (subTask is null)
        {
            return Result.Failure<SubTaskDto>(Error.NotFound("Subtask not found."));
        }

        var parent = await repository.GetForUpdateAsync(tenantId, subTask.TaskId, cancellationToken);
        if (parent is null)
        {
            return Result.Failure<SubTaskDto>(Error.NotFound("Task not found."));
        }

        if (TaskSplitLock.Check(parent) is { } splitLock)
        {
            return Result.Failure<SubTaskDto>(splitLock);
        }

        if (!access.CanManage(parent))
        {
            return Result.Failure<SubTaskDto>(NotTaskOwner());
        }

        var assigneeCheck = await ValidateSubTaskAssigneesAsync(
            tenantId, request.AssigneeUserIds ?? [], cancellationToken, subTask.Assignees.Select(a => a.UserId).ToList());
        if (assigneeCheck.IsFailure)
        {
            return Result.Failure<SubTaskDto>(assigneeCheck.Error);
        }

        subTask.UpdateDetails(request.Title, request.Importance, request.StartDate, request.EndDate, request.SortOrder);
        subTask.SetTimes(request.StartTime, request.EndTime);
        subTask.SetAssignees(request.AssigneeUserIds ?? []);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await activity.RecordAsync(subTask.TaskId, "Subtask updated", request.Title, cancellationToken);

        return Result.Success(await ToDtoAsync(subTask, cancellationToken));
    }

    public async Task<Result<SubTaskDto>> ChangeSubTaskStatusAsync(
        Guid subTaskId, ChangeSubTaskStatusRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure<SubTaskDto>(Error.Unauthorized());
        }

        var tenantId = currentUser.TenantId.Value;
        var subTask = await repository.GetSubTaskAsync(tenantId, subTaskId, cancellationToken);
        if (subTask is null)
        {
            return Result.Failure<SubTaskDto>(Error.NotFound("Subtask not found."));
        }

        var parent = await repository.GetForUpdateAsync(tenantId, subTask.TaskId, cancellationToken);
        if (parent is null)
        {
            return Result.Failure<SubTaskDto>(Error.NotFound("Task not found."));
        }

        if (TaskSplitLock.Check(parent) is { } splitLock)
        {
            return Result.Failure<SubTaskDto>(splitLock);
        }

        if (!access.CanManage(parent))
        {
            return Result.Failure<SubTaskDto>(NotTaskOwner());
        }

        subTask.SetStatus(request.Status);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        var activityLabel = request.Status switch
        {
            SubTaskStatus.Completed => "Subtask completed",
            SubTaskStatus.InProgress => "Subtask started",
            _ => "Subtask reopened"
        };
        await activity.RecordAsync(subTask.TaskId, activityLabel, subTask.Title, cancellationToken);

        return Result.Success(await ToDtoAsync(subTask, cancellationToken));
    }

    public async Task<Result<SubTaskDto>> GetSubTaskAsync(Guid subTaskId, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure<SubTaskDto>(Error.Unauthorized());
        }

        var subTask = await repository.GetSubTaskAsync(currentUser.TenantId.Value, subTaskId, cancellationToken);
        return subTask is null
            ? Result.Failure<SubTaskDto>(Error.NotFound("Subtask not found."))
            : Result.Success(await ToDtoAsync(subTask, cancellationToken));
    }

    public async Task<Result<IReadOnlyList<SubTaskDto>>> GetSubTasksAsync(Guid taskId, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure<IReadOnlyList<SubTaskDto>>(Error.Unauthorized());
        }

        var subTasks = await repository.GetSubTasksAsync(currentUser.TenantId.Value, taskId, cancellationToken);
        var users = await repository.GetUserSummariesAsync(
            subTasks.SelectMany(s => s.Assignees.Select(a => a.UserId)).Distinct().ToList(), cancellationToken);
        return Result.Success<IReadOnlyList<SubTaskDto>>(subTasks.Select(s => ToDto(s, users)).ToList());
    }

    public async Task<Result> DeleteSubTaskAsync(Guid subTaskId, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure(Error.Unauthorized());
        }

        var tenantId = currentUser.TenantId.Value;
        var subTask = await repository.GetSubTaskAsync(tenantId, subTaskId, cancellationToken);
        if (subTask is null)
        {
            return Result.Failure(Error.NotFound("Subtask not found."));
        }

        var parent = await repository.GetForUpdateAsync(tenantId, subTask.TaskId, cancellationToken);
        if (parent is null)
        {
            return Result.Failure(Error.NotFound("Task not found."));
        }

        if (TaskSplitLock.Check(parent) is { } splitLock)
        {
            return Result.Failure(splitLock);
        }

        if (!access.CanManage(parent))
        {
            return Result.Failure(NotTaskOwner());
        }

        if (parent.IsProject)
        {
            var count = await repository.CountSubTasksAsync(tenantId, subTask.TaskId, cancellationToken);
            if (count <= 1)
            {
                return Result.Failure(
                    Error.Validation("A project must keep at least one subtask. Delete the project instead."));
            }
        }

        var storedFiles = await repository.ClearLinksForSubTaskAsync(subTaskId, cancellationToken);
        repository.RemoveSubTask(subTask);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await DeleteStoredFilesAsync(storedFiles, cancellationToken);
        await activity.RecordAsync(subTask.TaskId, "Subtask deleted", subTask.Title, cancellationToken);

        return Result.Success();
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private async Task<Result> ValidateReferencesAsync(
        Guid tenantId,
        Guid? assignedUserId,
        Guid? assignedUserGroupId,
        IReadOnlyList<Guid>? assigneeUserIds,
        CancellationToken cancellationToken)
    {
        if (assignedUserId is { } userId && !await repository.UserExistsAsync(tenantId, userId, cancellationToken))
        {
            return Result.Failure(Error.Validation("The assigned user does not exist in this tenant."));
        }

        if (assignedUserGroupId is { } groupId
            && !await repository.UserGroupExistsAsync(tenantId, groupId, cancellationToken))
        {
            return Result.Failure(Error.Validation("The assigned team does not exist in this tenant."));
        }

        foreach (var id in (assigneeUserIds ?? []).Distinct())
        {
            if (!await repository.UserExistsAsync(tenantId, id, cancellationToken))
            {
                return Result.Failure(Error.Validation($"User {id} does not exist in this tenant."));
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// Where tasks are given to posts: the posts a request gives the task to and their holders as
    /// its people. Posts are sent, or people (older clients) - each by their post on the task, else
    /// their main post; someone with no post can't be given a task. A post newly given must have
    /// a holder; one the task already has may be vacant (its tasks wait for the next holder).
    /// Responsible: the full list after the request; Access: null when the request leaves it.
    /// Null altogether when tasks are given to people.
    /// </summary>
    private async Task<Result<PostPlan?>> PlanPostsAsync(
        Guid tenantId, TaskItem? task,
        IReadOnlyList<Guid>? responsiblePostIds, IReadOnlyList<Guid>? accessPostIds,
        IReadOnlyList<Guid>? responsibleUserIds, Guid? assignedUserId, IReadOnlyList<Guid>? accessUserIds,
        CancellationToken cancellationToken)
    {
        if (!taskPosts.Enabled)
        {
            return Result.Success<PostPlan?>(null);
        }

        var existing = task is null ? null : (await taskPosts.GetTaskPostsAsync(tenantId, [task.Id], cancellationToken)).GetValueOrDefault(task.Id);
        IReadOnlyList<Guid> existingResponsible = existing?.ResponsiblePostIds ?? [];
        IReadOnlyList<Guid> existingAccess = existing?.AccessPostIds ?? [];
        var noPost = Error.Validation("Tasks are given to posts: everyone made responsible or given access must hold a post.");

        async Task<List<Guid>?> PostsOfPeopleAsync(IReadOnlyList<Guid> users, IReadOnlyList<Guid> current)
        {
            var currentPosts = await taskPosts.GetPostsAsync(tenantId, current, cancellationToken);
            var main = await taskPosts.GetMainPostsAsync(tenantId, users, cancellationToken);
            var posts = new List<Guid>();
            foreach (var user in users.Distinct())
            {
                var onTask = current.Where(p => currentPosts.TryGetValue(p, out var post) && post.HolderUserId == user).ToList();
                if (onTask.Count > 0)
                {
                    posts.AddRange(onTask);
                }
                else if (main.TryGetValue(user, out var mainPost))
                {
                    posts.Add(mainPost);
                }
                else
                {
                    return null;
                }
            }

            return posts.Distinct().ToList();
        }

        var responsible = responsiblePostIds?.Where(id => id != Guid.Empty).Distinct().ToList();
        if (responsible is null)
        {
            if (responsibleUserIds is not null || assignedUserId is not null || task is null)
            {
                responsible = await PostsOfPeopleAsync(FinalResponsible(task, responsibleUserIds, assignedUserId), existingResponsible);
                if (responsible is null)
                {
                    return Result.Failure<PostPlan?>(noPost);
                }
            }
            else
            {
                responsible = existingResponsible.ToList();
            }
        }

        var accessPosts = accessPostIds?.Where(id => id != Guid.Empty).Distinct().ToList();
        if (accessPosts is null && accessUserIds is not null)
        {
            // The access list may repeat the responsible people: they are in already.
            var responsibleHolders = (await taskPosts.GetPostsAsync(tenantId, responsible, cancellationToken)).Values
                .Select(post => post.HolderUserId).OfType<Guid>().ToHashSet();
            accessPosts = await PostsOfPeopleAsync(accessUserIds.Where(id => !responsibleHolders.Contains(id)).ToList(), existingAccess);
            if (accessPosts is null)
            {
                return Result.Failure<PostPlan?>(noPost);
            }
        }

        var finalAccess = (accessPosts ?? existingAccess.ToList()).Where(id => !responsible.Contains(id)).ToList();
        var posts = await taskPosts.GetPostsAsync(tenantId, responsible.Concat(finalAccess).ToList(), cancellationToken);
        if (!responsible.Concat(finalAccess).All(posts.ContainsKey))
        {
            return Result.Failure<PostPlan?>(Error.Validation("Post was not found."));
        }

        var alreadyOnTask = existingResponsible.Concat(existingAccess).ToHashSet();
        if (responsible.Concat(finalAccess).Any(id => !alreadyOnTask.Contains(id) && !posts[id].IsActive))
        {
            return Result.Failure<PostPlan?>(Error.Validation("تخصیص وظیفه به سمت غیرفعال مجاز نیست."));
        }
        if (responsible.Concat(finalAccess).Any(id => !alreadyOnTask.Contains(id) && posts[id].HolderUserId is null))
        {
            return Result.Failure<PostPlan?>(Error.Validation("This post is vacant: tasks are given only to posts someone holds."));
        }

        var responsibleUsers = responsible.Select(id => posts[id].HolderUserId).OfType<Guid>().Distinct().ToList();
        var accessUsers = finalAccess.Select(id => posts[id].HolderUserId).OfType<Guid>().Where(id => !responsibleUsers.Contains(id)).Distinct().ToList();
        return Result.Success<PostPlan?>(new PostPlan(
            responsible,
            accessPosts is null ? null : finalAccess,
            responsibleUsers,
            accessPosts is null ? null : accessUsers));
    }

    internal sealed record PostPlan(List<Guid> Responsible, List<Guid>? Access, List<Guid> ResponsibleUsers, List<Guid>? AccessUsers);

    /// <summary>The posts one may give tasks to (filled ones), and whether tasks are given to posts at all.</summary>
    public async Task<Result<AssignablePostsDto>> ListAssignablePostsAsync(CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is not { } tenantId)
        {
            return Result.Failure<AssignablePostsDto>(Error.Unauthorized());
        }

        if (!taskPosts.Enabled)
        {
            return Result.Success(new AssignablePostsDto(false, []));
        }

        var posts = await taskPosts.ListPostsAsync(tenantId, cancellationToken);
        var limit = currentUser.UserId is { } me ? await assignmentScope.GetLimitAsync(tenantId, me, cancellationToken) : null;
        var reach = currentUser.UserId is { } self ? await reachScope.GetReachAsync(tenantId, self, cancellationToken) : null;
        var holders = await repository.GetUserSummariesAsync(posts.Select(p => p.HolderUserId).OfType<Guid>().Distinct().ToList(), cancellationToken);
        return Result.Success(new AssignablePostsDto(true, posts
            .Select(post => new AssignablePostDto(
                post.PostId, post.Title, post.Code, post.Place, post.HolderUserId,
                post.HolderUserId is { } holder && holders.TryGetValue(holder, out var user) ? user.DisplayName : null,
                post.HolderUserId is { } blocked
                    && ((limit is not null && limit.BlockedUserIds.Contains(blocked)) || (reach is not null && !reach.Contains(blocked)))))
            .ToList()));
    }

    /// <summary>
    /// Who is responsible after a request: its ResponsibleUserIds when sent; otherwise the single
    /// AssignedUserId older clients send - naming one of the current responsible people keeps
    /// them all (that one first), naming someone else makes them the only one, none clears it.
    /// </summary>
    private static List<Guid> FinalResponsible(TaskItem? task, IReadOnlyList<Guid>? requested, Guid? single)
    {
        if (requested is not null)
        {
            return requested.Where(id => id != Guid.Empty).Distinct().ToList();
        }

        var current = task?.ResponsibleUserIds ?? [];
        if (single is { } named && named != Guid.Empty)
        {
            return current.Contains(named) ? current.Where(id => id != named).Prepend(named).ToList() : [named];
        }

        return [];
    }

    /// <summary>
    /// Someone newly made responsible for the task, or newly given access to it, must be an
    /// active user of the task's organization - and, where the product limits it (see
    /// IWorkAssignmentScope), someone the signed-in user may give work to. People already on the
    /// task may stay as they are.
    /// </summary>
    private async Task<Result> ValidateNewPeopleAsync(
        Guid tenantId, TaskItem? task, IReadOnlyList<Guid> responsible, IReadOnlyList<Guid>? accessList, CancellationToken cancellationToken)
    {
        var newlyResponsible = responsible.Where(id => task is null || !task.IsResponsible(id)).ToList();
        foreach (var id in newlyResponsible)
        {
            if (!await repository.ActiveUserExistsAsync(tenantId, id, cancellationToken))
            {
                return Result.Failure(Error.Validation("The responsible user is not an active user of this organization."));
            }
        }

        // Where everyone is kept to their own company (see IUserReachScope): its people only.
        var reach = currentUser.UserId is { } me ? await reachScope.GetReachAsync(tenantId, me, cancellationToken) : null;
        if (reach is not null && newlyResponsible.Any(id => !reach.Contains(id)))
        {
            return Result.Failure(Error.Validation("You can give tasks only to people of your own company."));
        }

        if (newlyResponsible.Count > 0 && currentUser.UserId is { } assigner
            && await assignmentScope.GetLimitAsync(tenantId, assigner, cancellationToken) is { } limit
            && newlyResponsible.Any(limit.BlockedUserIds.Contains))
        {
            return Result.Failure(Error.Validation("You can give tasks only to people at your own level or below in the organization."));
        }

        foreach (var id in (accessList ?? []).Distinct().Where(id => task is null || task.Assignees.All(a => a.UserId != id)))
        {
            if (!responsible.Contains(id) && !await repository.ActiveUserExistsAsync(tenantId, id, cancellationToken))
            {
                return Result.Failure(Error.Validation("Only active users of this organization can be given access to the task."));
            }

            if (reach is not null && !reach.Contains(id))
            {
                return Result.Failure(Error.Validation("Only people of your own company can be given access to the task."));
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// Every subtask assignee must be an active user of the subtask's organization - and, where
    /// everyone is kept to their own company, each one newly added must be of the user's company.
    /// </summary>
    private async Task<Result> ValidateSubTaskAssigneesAsync(
        Guid tenantId, IReadOnlyList<Guid> assigneeUserIds, CancellationToken cancellationToken, IReadOnlyCollection<Guid>? current = null)
    {
        foreach (var id in assigneeUserIds.Distinct())
        {
            if (!await repository.ActiveUserExistsAsync(tenantId, id, cancellationToken))
            {
                return Result.Failure(Error.Validation("Only active users of this organization can be responsible for a subtask."));
            }
        }

        var added = assigneeUserIds.Distinct().Where(id => current is null || !current.Contains(id)).ToList();
        if (added.Count > 0 && currentUser.UserId is { } me
            && await reachScope.GetReachAsync(tenantId, me, cancellationToken) is { } reach
            && added.Any(id => !reach.Contains(id)))
        {
            return Result.Failure(Error.Validation("You can give tasks only to people of your own company."));
        }

        return Result.Success();
    }

    private async Task ApplyTagsAsync(
        Guid tenantId, Guid taskId, IReadOnlyList<string> tagNames, CancellationToken cancellationToken)
    {
        foreach (var name in tagNames.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct())
        {
            var tag = await tagRepository.GetByNameAsync(tenantId, name, cancellationToken);
            if (tag is null)
            {
                tag = new Tag(Guid.NewGuid(), tenantId, name);
                await tagRepository.AddAsync(tag, cancellationToken);
            }

            var existing = await tagRepository.FindLinkAsync(tag.Id, taskId, null, cancellationToken);
            if (existing is null)
            {
                await tagRepository.AddLinkAsync(TaskTag.ForTask(Guid.NewGuid(), tag.Id, taskId), cancellationToken);
            }
        }
    }

    internal static void ApplyRecurrence(RepetitiveTask schedule, RecurrenceInput input) =>
        schedule.UpdateSchedule(
            input.Frequency, input.IntervalWeeks, input.StartTime, input.EndTime,
            input.WeeklyDays, input.MonthlyDays, input.NthOccurrence, input.NthWeekday,
            input.StartDate, input.EndDate);

    private static TValue? Lookup<TValue>(IReadOnlyDictionary<Guid, TValue> source, Guid? key)
        where TValue : class =>
        key is { } id && source.TryGetValue(id, out var value) ? value : null;

    public async Task<Result> AddActivityEntryAsync(Guid taskId, CreateTaskActivityRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is null)
        {
            return Result.Failure(Error.Unauthorized());
        }

        if (string.IsNullOrWhiteSpace(request.Action) || request.Action.Trim().Length > 120)
        {
            return Result.Failure(Error.Validation("An activity action of 1-120 characters is required."));
        }

        if (request.Details is { Length: > 2000 })
        {
            return Result.Failure(Error.Validation("Activity details can be at most 2000 characters."));
        }

        var task = await repository.GetForUpdateAsync(currentUser.TenantId.Value, taskId, cancellationToken);
        if (task is null)
        {
            return Result.Failure(Error.NotFound("Task not found."));
        }

        // An entry lands in the history of the task's people (and in their notifications) under
        // the caller's name, so only someone who may change the task can write one. Being able to
        // see a task is not enough.
        if (!access.CanManage(task))
        {
            return Result.Failure(NotTaskOwner());
        }

        await activity.RecordAsync(taskId, request.Action.Trim(), request.Details?.Trim(), cancellationToken);
        return Result.Success();
    }

    /// <summary>Tells the people of a task who became responsible, stopped being responsible, or got access.</summary>
    private async Task PublishPeopleChangesAsync(
        TaskItem task, IReadOnlyCollection<Guid> responsibleBefore, IReadOnlyCollection<Guid> peopleBefore, CancellationToken cancellationToken)
    {
        foreach (var (kind, userIds) in TaskPeople.Changes(responsibleBefore, peopleBefore, task, currentUser.UserId))
        {
            await notices.PublishAsync(
                new TaskNotice(task.TenantId, task.Id, task.Title, currentUser.UserId, kind, kind.ToString(), null, userIds),
                cancellationToken);
        }
    }

    /// <summary>Removes file contents after the rows are gone (never before: a failed save keeps both).</summary>
    private async Task DeleteStoredFilesAsync(IReadOnlyList<string> storageKeys, CancellationToken cancellationToken)
    {
        foreach (var key in storageKeys)
        {
            await fileStorage.DeleteAsync(key, cancellationToken);
        }
    }

    internal static TagDto ToDto(Tag tag) => new(tag.Id, tag.Name, tag.Color);

    internal static TaskFileDto ToDto(TaskFile link) => new(
        link.Id,
        link.FileId,
        link.File?.OriginalFileName ?? string.Empty,
        link.File?.ContentType ?? string.Empty,
        link.File?.FileSizeBytes ?? 0,
        link.File?.UploadedByUserId,
        link.File?.CreatedAtUtc ?? default);

    internal static SubTaskDto ToDto(SubTask subTask, IReadOnlyDictionary<Guid, UserSummaryDto>? users = null) => new(
        subTask.Id,
        subTask.TaskId,
        subTask.Title,
        subTask.StartDate,
        subTask.EndDate,
        subTask.Importance,
        subTask.IsCompleted,
        subTask.SortOrder,
        subTask.Tags.Where(t => t.Tag is not null).Select(t => ToDto(t.Tag!)).ToList(),
        subTask.Files.Select(ToDto).ToList(),
        subTask.CreatedAtUtc,
        subTask.IsGeneratedOccurrence,
        subTask.StartTime,
        subTask.EndTime,
        subTask.Assignees
            .Select(a => users is not null && users.TryGetValue(a.UserId, out var u) ? u : null)
            .Where(u => u is not null)
            .Select(u => u!)
            .ToList(),
        subTask.Status,
        subTask.ActualStartedAtUtc,
        subTask.ActualCompletedAtUtc);

    private async Task<SubTaskDto> ToDtoAsync(SubTask subTask, CancellationToken cancellationToken)
    {
        var users = await repository.GetUserSummariesAsync(
            subTask.Assignees.Select(a => a.UserId).Distinct().ToList(), cancellationToken);
        return ToDto(subTask, users);
    }

    internal static RepetitiveTaskDto ToDto(RepetitiveTask schedule) => new(
        schedule.Id,
        schedule.TaskId,
        schedule.Frequency,
        schedule.IntervalWeeks,
        schedule.StartTime,
        schedule.EndTime,
        schedule.WeeklyDays,
        schedule.MonthlyDays,
        schedule.NthOccurrence,
        schedule.NthWeekday,
        schedule.StartDate,
        schedule.EndDate,
        schedule.NextExecutionAtUtc,
        schedule.LastExecutionAtUtc,
        schedule.IsActive);

    private async Task<TaskDto> ToDtoAsync(TaskItem task, CancellationToken cancellationToken) =>
        (await ToDtosAsync([task], includePosts: true, cancellationToken))[0];

    /// <summary>The user may read the task's conversation: its owner, a responsible person or a stand-in.</summary>
    private bool CanReadConversation(TaskItem task) => currentUser.UserId is { } userId
        && (task.OwnerUserId == userId || task.IsResponsible(userId)
            || task.Assignees.Any(a => a.UserId == userId && a.IsActing));

    /// <summary>
    /// The full DTOs of these tasks. The people, teams, posts and comment counts of ALL of them are read together
    /// (one query each), not once per task - what makes a whole page of tasks cost as little as one.
    /// </summary>
    private async Task<IReadOnlyList<TaskDto>> ToDtosAsync(IReadOnlyList<TaskItem> tasks, bool includePosts, CancellationToken cancellationToken)
    {
        if (tasks.Count == 0)
        {
            return [];
        }

        var tenantId = tasks[0].TenantId;
        var taskIds = tasks.Select(t => t.Id).ToList();

        var postsOf = includePosts && taskPosts.Enabled
            ? await taskPosts.GetTaskPostsAsync(tenantId, taskIds, cancellationToken)
            : null;
        var postRolesByTask = new Dictionary<Guid, List<(Guid Id, string Role)>>();
        foreach (var task in tasks)
        {
            if (postsOf is not null && postsOf.TryGetValue(task.Id, out var set))
            {
                postRolesByTask[task.Id] = (set.OwnerPostId is { } ownerPost ? new[] { (Id: ownerPost, Role: "owner") } : [])
                    .Concat(set.ResponsiblePostIds.Select(id => (Id: id, Role: "responsible")))
                    .Concat(set.AccessPostIds.Select(id => (Id: id, Role: "access")))
                    .ToList();
            }
        }

        var postIds = postRolesByTask.Values.SelectMany(roles => roles.Select(p => p.Id)).Distinct().ToList();
        var postInfo = postIds.Count > 0
            ? await taskPosts.GetPostsAsync(tenantId, postIds, cancellationToken)
            : new Dictionary<Guid, WorkPost>();

        var userIds = new List<Guid>();
        foreach (var task in tasks)
        {
            if (task.OwnerUserId is { } owner) userIds.Add(owner);
            userIds.AddRange(task.ResponsibleUserIds);
            userIds.AddRange(task.Assignees.Select(a => a.UserId));
            userIds.AddRange(task.SubTasks.SelectMany(s => s.Assignees.Select(a => a.UserId)));
        }

        userIds.AddRange(postInfo.Values.Select(p => p.HolderUserId).OfType<Guid>());

        var users = await repository.GetUserSummariesAsync(userIds.Distinct().ToList(), cancellationToken);
        var groupIds = tasks.Where(t => t.AssignedUserGroupId.HasValue).Select(t => t.AssignedUserGroupId!.Value).Distinct().ToList();
        var groups = groupIds.Count > 0
            ? await repository.GetUserGroupSummariesAsync(groupIds, cancellationToken)
            : new Dictionary<Guid, UserGroupSummaryDto>();

        // Counted only for tasks whose conversation this user may read (the same rule as the comments themselves).
        var readable = tasks.Where(CanReadConversation).Select(t => t.Id).ToList();
        var commentCounts = readable.Count > 0
            ? await repository.CountCommentsAsync(tenantId, readable, cancellationToken)
            : new Dictionary<Guid, int>();

        var splits = await LoadSplitInfoAsync(tasks, cancellationToken);

        TaskDto ToTaskDto(TaskItem task)
        {
            var hasPosts = postRolesByTask.TryGetValue(task.Id, out var postRoles);
            return new TaskDto(
                task.Id,
                task.Title,
                task.Description,
                task.IsProject,
                task.Recurrence is not null,
                task.Status,
                task.Priority,
                task.DueDate,
                task.ActualCompletionDateUtc,
                Lookup(users, task.OwnerUserId),
                Lookup(users, task.AssignedUserId),
                Lookup(groups, task.AssignedUserGroupId),
                task.Assignees
                    .Where(a => !a.IsActing)
                    .Select(a => users.TryGetValue(a.UserId, out var u) ? u : null)
                    .Where(u => u is not null)
                    .Select(u => u!)
                    .ToList(),
                task.AllowAssigneeStatusUpdate,
                task.CharterDescription,
                task.CharterProjectManager,
                task.CharterStartDate,
                task.CharterEndDate,
                task.SubTasks.OrderBy(s => s.SortOrder).Select(s => ToDto(s, users)).ToList(),
                task.Tags.Where(t => t.Tag is not null).Select(t => ToDto(t.Tag!)).ToList(),
                task.Files.Select(ToDto).ToList(),
                task.Recurrence is null ? null : ToDto(task.Recurrence),
                task.CreatedAtUtc,
                task.ModifiedAtUtc,
                task.DueTime,
                task.CharterStartTime,
                task.CharterEndTime,
                task.ResponsibleUserIds
                    .Select(id => users.TryGetValue(id, out var u) ? u : null)
                    .Where(u => u is not null)
                    .Select(u => u!)
                    .ToList(),
                !hasPosts
                    ? null
                    : postRoles!.Where(p => postInfo.ContainsKey(p.Id)).Select(p =>
                    {
                        var post = postInfo[p.Id];
                        return new TaskPostDto(
                            post.PostId, p.Role, post.Title, post.Code, post.Place, post.HolderUserId,
                            post.HolderUserId is { } holder && users.TryGetValue(holder, out var u) ? u.DisplayName : null);
                    }).ToList(),
                task.Assignees
                    .Where(a => a.IsActing && users.ContainsKey(a.UserId))
                    .Select(a => new TaskStandInDto(a.UserId, users[a.UserId].DisplayName, a.ActingNote))
                    .ToList(),
                task.ParentTaskId,
                task.RowVersion is { Length: > 0 } version ? Convert.ToBase64String(version) : null,
                task.ArchivedAtUtc,
                task.CustomStatusId,
                task.ReviewStatus,
                task.ReviewSubmittedAtUtc,
                task.ReviewDecidedAtUtc,
                task.ReviewComment,
                task.SourceType,
                task.SourceId,
                task.BlockedReason,
                task.EstimatedMinutes,
                task.SlaDueAtUtc,
                task.SlaBreachedAtUtc,
                commentCounts.TryGetValue(task.Id, out var commentCount) ? commentCount : 0,
                splits.TryGetValue(task.Id, out var split) ? split : null);
        }

        return tasks.Select(ToTaskDto).ToList();
    }

    /// <summary>
    /// The split side of those tasks that have one - the parts of a split task, the task a part came from - in a few
    /// queries for all of them together (and none when no task of the page is either, which is nearly always).
    /// Only what the signed-in user may see is named: the other parts and a split task they cannot open are not shown
    /// (the other parts are only counted).
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, TaskSplitDto>> LoadSplitInfoAsync(IReadOnlyList<TaskItem> tasks, CancellationToken cancellationToken)
    {
        var split = tasks.Where(t => t.IsSplit).ToList();
        var parts = tasks.Where(t => t.SplitFromTaskId is not null).ToList();
        if (split.Count == 0 && parts.Count == 0)
        {
            return new Dictionary<Guid, TaskSplitDto>();
        }

        var tenantId = tasks[0].TenantId;
        var splitIds = split.Select(t => t.Id).ToList();
        var rows = split.Count > 0
            ? await repository.ListSplitPartsAsync(tenantId, splitIds, onlyVisible: true, cancellationToken)
            : [];
        var counts = split.Count > 0
            ? (await repository.CountSplitPartsAsync(tenantId, splitIds, cancellationToken)).ToDictionary(c => c.SourceId)
            : new Dictionary<Guid, SplitCount>();
        var sourceIds = parts.Select(t => t.SplitFromTaskId!.Value).Distinct().ToList();
        var sources = sourceIds.Count > 0
            ? (await repository.ListVisibleSplitSourcesAsync(tenantId, sourceIds, cancellationToken)).ToDictionary(x => x.Id)
            : new Dictionary<Guid, SplitSourceRow>();
        var people = await repository.GetUserSummariesAsync(rows.Select(r => r.ResponsibleUserId).OfType<Guid>().Distinct().ToList(), cancellationToken);

        var result = new Dictionary<Guid, TaskSplitDto>();
        foreach (var task in split)
        {
            var own = rows.Where(r => r.SourceId == task.Id).Select(r => new SplitPartDto(
                r.Id, r.Title, r.Status, r.DueDate, r.ResponsibleUserId is { } id && people.TryGetValue(id, out var person) ? person : null)).ToList();
            var count = counts.TryGetValue(task.Id, out var c) ? c : new SplitCount(task.Id, own.Count, own.Count(p => p.Status == TaskItemStatus.Completed));
            result[task.Id] = new TaskSplitDto(task.SplitAtUtc, null, own, count.Completed, count.Total);
        }

        foreach (var task in parts)
        {
            var source = task.SplitFromTaskId is { } from && sources.TryGetValue(from, out var row)
                ? new SplitSourceDto(row.Id, row.Title, row.Status)
                : null;
            result[task.Id] = result.TryGetValue(task.Id, out var both)
                ? both with { Source = source, FromSplit = true }
                : new TaskSplitDto(null, source, [], 0, 0, FromSplit: true);
        }

        return result;
    }
}
