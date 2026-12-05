using Nexus.TaskManagement.Domain;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.TaskManagement.Application;

public sealed record HandoffTaskRequest(Guid? ToUserId, Guid? ToGroupId, string Note);

public interface ITaskHandoffService
{
    Task<Result> HandoffAsync(Guid taskId, HandoffTaskRequest request, CancellationToken cancellationToken);
}

/// <summary>Referral (ارجاع) between teams (CAT-110), the hand-off: the task goes to another person and/or team, with a note that stays on it as a comment.</summary>
public sealed class TaskHandoffService(
    ITaskRepository taskRepository,
    ITaskCommentRepository comments,
    ITaskAccessScope access,
    ITaskActivityService activity,
    ITaskManagementUnitOfWork unitOfWork,
    ICurrentUserContext currentUser,
    ITaskRepository people,
    NexusCore.Application.Identity.Interfaces.IUserReachScope reachScope,
    NexusCore.Application.Identity.Interfaces.IWorkAssignmentScope assignmentScope,
    NexusCore.Application.Identity.Interfaces.ITaskPosts? taskPosts = null) : ITaskHandoffService
{
    public async Task<Result> HandoffAsync(Guid taskId, HandoffTaskRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is not { } tenantId || currentUser.UserId is not { } me) return Result.Failure(Error.Unauthorized());
        if (request.ToUserId is null && request.ToGroupId is null) return Result.Failure(Error.Validation("گیرنده‌ی ارجاع (فرد یا تیم) را مشخص کنید."));
        if (string.IsNullOrWhiteSpace(request.Note)) return Result.Failure(Error.Validation("توضیح ارجاع را بنویسید."));
        if (request.Note.Length > 2000) return Result.Failure(Error.Validation("توضیح ارجاع بیش از حد طولانی است."));

        var task = await taskRepository.GetByIdAsync(tenantId, taskId, cancellationToken);
        if (task is null) return Result.Failure(Error.NotFound("فعالیت پیدا نشد."));
        if (TaskSplitLock.Check(task) is { } splitLock) return Result.Failure(splitLock);
        if (!(access.CanManage(task) || task.IsResponsible(me)))
            return Result.Failure(Error.Forbidden("فقط مالک، مسئول یا مدیر فعالیت می‌تواند آن را ارجاع دهد."));
        if (task.Status is TaskItemStatus.Completed or TaskItemStatus.Paused or TaskItemStatus.Pending) return Result.Failure(Error.Validation("فعالیت متوقف یا خاتمه‌یافته را نمی‌توان ارجاع داد."));

        // The same rules as giving a task to someone in the ordinary way: an active person of the organization,
        // of the user's own company where that is enforced, and - where the product limits it - only at the user's
        // own level or below in the hierarchy. A hand-off must not be a way round them.
        if (request.ToUserId is { } target && !task.IsResponsible(target))
        {
            if (!await people.ActiveUserExistsAsync(tenantId, target, cancellationToken))
                return Result.Failure(Error.Validation("گیرنده‌ی ارجاع کاربر فعال این سازمان نیست."));
            var reach = await reachScope.GetReachAsync(tenantId, me, cancellationToken);
            if (reach is not null && !reach.Contains(target))
                return Result.Failure(Error.Forbidden("فقط می‌توانید به افراد شرکت خودتان ارجاع دهید."));
            if (await assignmentScope.GetLimitAsync(tenantId, me, cancellationToken) is { } limit && limit.BlockedUserIds.Contains(target))
                return Result.Failure(Error.Forbidden("فقط می‌توانید به افراد هم‌سطح یا پایین‌تر از خودتان در سازمان ارجاع دهید."));
        }
        if (request.ToGroupId is { } team && !await people.UserGroupExistsAsync(tenantId, team, cancellationToken))
            return Result.Failure(Error.Validation("تیم گیرنده پیدا نشد."));

        if (request.ToUserId is { } user) task.SetResponsibleUsers([user]);
        if (request.ToGroupId is { } group) task.SetAssignedGroup(group);

        await comments.AddAsync(new TaskComment(Guid.NewGuid(), tenantId, taskId, me, $"ارجاع کار: {request.Note.Trim()}"), cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        // Where tasks are given to posts, the responsible post follows the person: the new person's main post.
        if (request.ToUserId is { } to && taskPosts is { Enabled: true }
            && (await taskPosts.GetMainPostsAsync(tenantId, [to], cancellationToken)).TryGetValue(to, out var post))
        {
            await taskPosts.SetTaskPostsAsync(tenantId, taskId, null, [post], null, cancellationToken);
        }

        await activity.RecordAsync(taskId, "Task handed off", request.Note.Trim(), cancellationToken);
        return Result.Success();
    }
}
