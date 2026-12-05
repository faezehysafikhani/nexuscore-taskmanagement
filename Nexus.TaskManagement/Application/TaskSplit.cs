using Nexus.TaskManagement.Application.Dtos;
using Nexus.TaskManagement.Domain;
using NexusCore.Application.Files;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.TaskManagement.Application;

/// <summary>A part of a split task as one row (see <see cref="ITaskRepository.ListSplitPartsAsync"/>).</summary>
public sealed record SplitPartRow(Guid Id, Guid SourceId, string Title, TaskItemStatus Status, DateOnly DueDate, Guid? ResponsibleUserId);

/// <summary>How many parts a split task has and how many of them are completed.</summary>
public sealed record SplitCount(Guid SourceId, int Total, int Completed);

/// <summary>A task a part came from, as far as the signed-in user may see it.</summary>
public sealed record SplitSourceRow(Guid Id, string Title, TaskItemStatus Status);

/// <summary>A new task that is built and tracked but not saved yet: the caller saves, then finishes it.</summary>
internal sealed record PreparedTask(TaskItem Task, TaskService.PostPlan? Plan);

/// <summary>
/// Creating a task in two steps, so that several can be saved together: <see cref="PrepareAsync"/> runs every
/// rule of creating a task and tracks the new one without saving; once the caller has saved,
/// <see cref="FinishAsync"/> does what follows a created task (its posts and first history line).
/// </summary>
internal interface ITaskAssembler
{
    Task<Result<PreparedTask>> PrepareAsync(CreateTaskRequest request, CancellationToken cancellationToken);
    Task FinishAsync(PreparedTask prepared, CancellationToken cancellationToken);
}

public interface ITaskSplitService
{
    Task<Result<SplitTaskResultDto>> SplitAsync(Guid taskId, SplitTaskRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// When every part of a split task is done, those who may split it - its owner, a manager or a responsible person
    /// holding Tasks.Split - approve, and only then the split task is finished.
    /// </summary>
    Task<Result> ApproveAsync(Guid taskId, CancellationToken cancellationToken);
}

/// <summary>
/// A split task follows its parts: when every part is done it is not finished by itself - somebody who may split it
/// approves first (<see cref="ITaskSplitService.ApproveAsync"/>) - and when a part is opened again after that, it is open again.
/// </summary>
public interface ITaskSplitProgress
{
    /// <summary>Call after a task's status was saved (or it was deleted); does nothing unless the task is a part of a split one.</summary>
    Task OnStatusChangedAsync(TaskItem task, CancellationToken cancellationToken);
}

/// <summary>Saving would have changed or deleted a split task; the endpoints answer it with 409 (see RequestValidationFilter).</summary>
public sealed class TaskSplitLockedException() : Exception("A split task cannot be changed or deleted; its parts carry on the work.");

/// <summary>What a split task refuses: everything that would change it. Its parts are where the work goes on.</summary>
internal static class TaskSplitLock
{
    public const string Message = "این فعالیت به چند فعالیت تقسیم شده و دیگر قابل تغییر نیست؛ کار روی بخش‌های آن ادامه پیدا می‌کند.";

    /// <summary>A failure when the task is split, otherwise null.</summary>
    public static Error? Check(TaskItem task) => task.IsSplit ? Error.Conflict(Message) : null;
}

public sealed class TaskSplitProgress(
    ITaskRepository repository,
    ITaskManagementUnitOfWork unitOfWork,
    ITaskActivityService activity) : ITaskSplitProgress
{
    public async Task OnStatusChangedAsync(TaskItem task, CancellationToken cancellationToken)
    {
        if (task.SplitFromTaskId is not { } sourceId)
        {
            return;
        }

        // The split task may be one this user cannot reach any more: this is bookkeeping, not their action.
        var source = await repository.GetSplitSourceForUpdateAsync(task.TenantId, sourceId, cancellationToken);
        if (source is null || !source.IsSplit)
        {
            return;
        }

        var parts = await repository.ListSplitPartsAsync(task.TenantId, [sourceId], onlyVisible: false, cancellationToken);
        if (parts.Count == 0)
        {
            return;
        }

        var open = parts.Count(part => part.Status != TaskItemStatus.Completed);
        if (open == 0 && source.Status != TaskItemStatus.Completed)
        {
            // Not finished by itself: those who may split it are told it waits for their approval.
            await activity.RecordAsync(sourceId, "Split completed", null, cancellationToken);
        }
        else if (open > 0 && source.Status == TaskItemStatus.Completed)
        {
            source.ChangeStatus(TaskItemStatus.InProgress, DateTimeOffset.UtcNow);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await activity.RecordAsync(sourceId, "Split reopened", task.Title, cancellationToken);
        }
    }
}

/// <summary>
/// Splitting a task into several (تقسیم کار): each part becomes a task of its own - owned by the person splitting, who
/// hands the work out - given to its own people (they may keep one) - the
/// person splitting may keep one - and the task being split stays as the record of what was asked, but locked:
/// nobody works on it any more, its status follows its parts. Every part is made by the ordinary rules of creating
/// a task (so the same checks on people, days and posts hold), and the parts, the copied attachments and the mark on
/// the split task are saved together.
/// </summary>
internal sealed class TaskSplitService(
    ITaskRepository repository,
    ITaskAssembler assembler,
    ITaskCommentRepository comments,
    ITaskFileRepository files,
    IFileStorage fileStorage,
    ITaskAccessScope access,
    ITaskActivityService activity,
    ITaskManagementUnitOfWork unitOfWork,
    ICurrentUserContext currentUser,
    NexusCore.Application.Identity.Interfaces.ITaskPosts taskPosts) : ITaskSplitService
{
    public const int MaxParts = 20;

    /// <summary>
    /// Who may split a task and approve its end: whoever made it (its owner - for a part of a split task, whoever split
    /// it), without any permission; and its manager or a responsible person who holds Tasks.Split.
    /// </summary>
    private bool MayAct(TaskItem task, Guid me) =>
        task.OwnerUserId == me
        || (currentUser.HasPermission(Nexus.TaskManagement.Permissions.TaskManagementPermissions.Split) && (access.CanManage(task) || task.IsResponsible(me)));

    /// <summary>
    /// The owner of the split task asked for all of it, so they see every part - whoever splits it and whoever each part
    /// goes to - without being made responsible: they are put on the part's access list. This is not giving the part to
    /// them, so the limits of giving work to people do not apply; where tasks go to posts, it is their main post that is
    /// put on the part (nothing is added if they hold none).
    /// </summary>
    private async Task<PreparedTask> LetOwnerSeeAsync(
        PreparedTask item, TaskItem source, Guid tenantId, Guid me, IReadOnlyList<Guid>? responsible, CancellationToken cancellationToken)
    {
        if (source.OwnerUserId is not { } owner || owner == me || (responsible?.Contains(owner) ?? false))
        {
            return item;
        }

        item.Task.AssignUsers(item.Task.Assignees.Where(a => !a.IsResponsible && !a.IsActing).Select(a => a.UserId).Append(owner));
        if (item.Plan is { } plan && taskPosts.Enabled
            && (await taskPosts.GetMainPostsAsync(tenantId, [owner], cancellationToken)).TryGetValue(owner, out var ownerPost)
            && !plan.Responsible.Contains(ownerPost))
        {
            item = item with { Plan = plan with { Access = (plan.Access ?? []).Append(ownerPost).Distinct().ToList() } };
        }

        return item;
    }

    public async Task<Result<SplitTaskResultDto>> SplitAsync(Guid taskId, SplitTaskRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is not { } tenantId || currentUser.UserId is not { } me)
        {
            return Result.Failure<SplitTaskResultDto>(Error.Unauthorized());
        }

        var parts = request.Parts ?? [];
        if (parts.Count < 2)
        {
            return Result.Failure<SplitTaskResultDto>(Error.Validation("برای تقسیم، دست‌کم دو بخش لازم است."));
        }

        if (parts.Count > MaxParts)
        {
            return Result.Failure<SplitTaskResultDto>(Error.Validation($"یک فعالیت را حداکثر به {MaxParts} بخش می‌توان تقسیم کرد."));
        }

        var task = await repository.GetByIdAsync(tenantId, taskId, cancellationToken);
        if (task is null)
        {
            return Result.Failure<SplitTaskResultDto>(Error.NotFound("فعالیت پیدا نشد."));
        }

        if (!MayAct(task, me))
        {
            return Result.Failure<SplitTaskResultDto>(Error.Forbidden("فقط سازنده‌ی فعالیت، یا مالک، مدیر و مسئولی که مجوز «تقسیم فعالیت» دارد، می‌تواند آن را تقسیم کند."));
        }

        if (TaskSplitLock.Check(task) is { } locked)
        {
            return Result.Failure<SplitTaskResultDto>(locked);
        }

        if (task.Status is TaskItemStatus.Completed or TaskItemStatus.Paused or TaskItemStatus.Pending)
        {
            return Result.Failure<SplitTaskResultDto>(Error.Validation("فعالیت متوقف یا خاتمه‌یافته را نمی‌توان تقسیم کرد."));
        }

        if (task.IsProject || task.IsRecurring)
        {
            return Result.Failure<SplitTaskResultDto>(Error.Validation("پروژه و فعالیت تکرارشونده را نمی‌توان تقسیم کرد."));
        }

        var note = request.Note?.Trim();
        if (note is { Length: > 2000 })
        {
            return Result.Failure<SplitTaskResultDto>(Error.Validation("توضیح تقسیم بیش از حد طولانی است."));
        }

        var prepared = new List<PreparedTask>(parts.Count);
        var copies = new List<(PreparedTask Part, TaskFileAsset Source)>();
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            var label = $"بخش {i + 1}: ";
            if (string.IsNullOrWhiteSpace(part.Title))
            {
                return Result.Failure<SplitTaskResultDto>(Error.Validation(label + "عنوان را بنویسید."));
            }

            var due = part.DueDate ?? task.DueDate;
            var dueTime = part.DueDate is null || part.DueDate == task.DueDate ? part.DueTime ?? task.DueTime : part.DueTime;
            if (due > task.DueDate || (due == task.DueDate && task.DueTime is { } limit && dueTime is { } wanted && wanted > limit))
            {
                return Result.Failure<SplitTaskResultDto>(Error.Validation(label + "موعد بخش نمی‌تواند از موعد فعالیت اصلی دیرتر باشد."));
            }

            var attachments = new List<TaskFileAsset>();
            foreach (var linkId in (part.FileLinkIds ?? []).Distinct())
            {
                var link = task.Files.FirstOrDefault(f => f.Id == linkId);
                if (link?.File is null)
                {
                    return Result.Failure<SplitTaskResultDto>(Error.Validation(label + "پیوست انتخاب‌شده در فعالیت اصلی پیدا نشد."));
                }

                attachments.Add(link.File);
            }

            var created = await assembler.PrepareAsync(
                new CreateTaskRequest(
                    Title: part.Title.Trim(), DueDate: due, Priority: part.Priority ?? task.Priority, Description: part.Description,
                    AssignedUserGroupId: part.AssignedUserGroupId, DueTime: dueTime, ResponsibleUserIds: part.ResponsibleUserIds),
                cancellationToken);
            if (created.IsFailure)
            {
                return Result.Failure<SplitTaskResultDto>(Error.Validation(label + created.Error.Message));
            }

            var item = created.Value;
            item.Task.SetSplitSource(task.Id);
            item = await LetOwnerSeeAsync(item, task, tenantId, me, part.ResponsibleUserIds, cancellationToken);
            prepared.Add(item);
            copies.AddRange(attachments.Select(a => (Part: item, Source: a)));
        }

        // From now on the work goes on in the parts: the split task is under way.
        task.MarkSplit(DateTimeOffset.UtcNow);
        task.ChangeStatus(TaskItemStatus.InProgress, DateTimeOffset.UtcNow);
        if (!string.IsNullOrEmpty(note))
        {
            await comments.AddAsync(new TaskComment(Guid.NewGuid(), tenantId, taskId, me, $"تقسیم کار: {note}"), cancellationToken);
        }

        // The attachments a part was given are copies of their own (deleting one never touches another task's file).
        var storedKeys = new List<string>();
        try
        {
            foreach (var (part, source) in copies)
            {
                await using var content = await fileStorage.OpenReadAsync(source.StoragePath, cancellationToken);
                if (content is null)
                {
                    throw new InvalidOperationException($"The contents of '{source.OriginalFileName}' are missing from storage.");
                }

                var stored = await fileStorage.SaveAsync(source.OriginalFileName, source.ContentType, content, cancellationToken);
                storedKeys.Add(stored.StorageKey);
                var fileId = Guid.NewGuid();
                var asset = new TaskFileAsset(fileId, tenantId, source.OriginalFileName, stored.StorageKey, source.ContentType, source.FileSizeBytes, stored.StorageKey, me);
                await files.AddAsync(asset, TaskFile.ForTask(Guid.NewGuid(), fileId, part.Task.Id), cancellationToken);
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || storedKeys.Count > 0)
        {
            foreach (var key in storedKeys)
            {
                await fileStorage.DeleteAsync(key, CancellationToken.None);
            }

            if (ex is InvalidOperationException missing && missing.Message.Contains("missing from storage", StringComparison.Ordinal))
            {
                return Result.Failure<SplitTaskResultDto>(Error.Validation("یکی از پیوست‌های فعالیت اصلی در دسترس نیست و کپی نشد."));
            }

            throw;
        }

        foreach (var item in prepared)
        {
            await assembler.FinishAsync(item, cancellationToken);
            await activity.RecordAsync(item.Task.Id, "Created from split", $"از فعالیت «{task.Title}»", cancellationToken);
        }

        var summary = $"به {prepared.Count} فعالیت: " + string.Join(" | ", prepared.Select(p => p.Task.Title));
        await activity.RecordAsync(taskId, "Task split", note is { Length: > 0 } ? $"{summary} | {note}" : summary, cancellationToken);

        return Result.Success(new SplitTaskResultDto(taskId, prepared.Select(p => p.Task.Id).ToList()));
    }

    public async Task<Result> ApproveAsync(Guid taskId, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is not { } tenantId || currentUser.UserId is not { } me)
        {
            return Result.Failure(Error.Unauthorized());
        }

        var task = await repository.GetByIdAsync(tenantId, taskId, cancellationToken);
        if (task is null)
        {
            return Result.Failure(Error.NotFound("فعالیت پیدا نشد."));
        }

        if (!task.IsSplit)
        {
            return Result.Failure(Error.Validation("این فعالیت تقسیم نشده است."));
        }

        if (!MayAct(task, me))
        {
            return Result.Failure(Error.Forbidden("فقط سازنده‌ی فعالیت، یا مالک، مدیر و مسئولی که مجوز «تقسیم فعالیت» دارد، می‌تواند پایان آن را تأیید کند."));
        }

        if (task.Status == TaskItemStatus.Completed)
        {
            return Result.Failure(Error.Conflict("پایان این فعالیت قبلاً تأیید شده است."));
        }

        var parts = await repository.ListSplitPartsAsync(tenantId, [taskId], onlyVisible: false, cancellationToken);
        if (parts.Count == 0 || parts.Any(p => p.Status != TaskItemStatus.Completed))
        {
            return Result.Failure(Error.Validation("تا همه‌ی بخش‌ها خاتمه نیافته‌اند، پایان فعالیت قابل تأیید نیست."));
        }

        task.ChangeStatus(TaskItemStatus.Completed, DateTimeOffset.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await activity.RecordAsync(taskId, "Split approved", null, cancellationToken);
        return Result.Success();
    }
}
