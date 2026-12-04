using Microsoft.EntityFrameworkCore;
using Nexus.TaskManagement.Application;
using Nexus.TaskManagement.Domain;
using Nexus.TaskManagement.Infrastructure;
using NexusCore.Application.Identity.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.Integrations.CommercialWork;

public sealed record PoolTaskDto(
    Guid TaskId, string Title, string? Description, DateOnly DueDate, string Priority, int? EstimatedMinutes,
    Guid PostedByUserId, string? PostedByName, DateTimeOffset PostedAtUtc, Guid? ClaimedByUserId, string? ClaimedByName, DateTimeOffset? ClaimedAtUtc, bool ClaimerStillResponsible = true);

/// <param name="OverCapacity">The claimer's open work plus this task would not fit in a normal week (a warning; the claim stands).</param>
public sealed record ClaimResultDto(PoolTaskDto Task, bool OverCapacity, int FreeMinutesBefore);

public sealed record PostToPoolRequest(Guid TaskId);

/// <summary>A task created straight into the pool: nobody is responsible for it, anyone may take it.</summary>
public sealed record CreatePoolTaskRequest(string Title, string? Description, DateOnly DueDate, string? Priority, int? EstimatedMinutes);

public interface ITaskPoolService
{
    /// <param name="scope">"open": waiting to be claimed. "posted": what the caller put up (any state). "claimed": what the caller took and still holds.</param>
    Task<Result<IReadOnlyList<PoolTaskDto>>> ListAsync(Guid tenantId, Guid userId, string scope, CancellationToken ct);
    Task<Result<PoolTaskDto>> PostAsync(Guid tenantId, Guid userId, Guid taskId, CancellationToken ct);
    Task<Result<PoolTaskDto>> CreateAsync(Guid tenantId, Guid userId, CreatePoolTaskRequest request, CancellationToken ct);
    Task<Result<ClaimResultDto>> ClaimAsync(Guid tenantId, Guid userId, Guid taskId, CancellationToken ct);
    Task<Result<PoolTaskDto>> ReleaseAsync(Guid tenantId, Guid userId, Guid taskId, CancellationToken ct);
    Task<Result> WithdrawAsync(Guid tenantId, Guid userId, Guid taskId, CancellationToken ct);
}

/// <summary>
/// The task pool: the creator of a task nobody is responsible for yet puts it up, and anyone of the organization with free hands
/// takes it. Taking is one conditional update on the pool row, so two people taking at the same moment cannot both win. Tasks
/// are read with IgnoreQueryFilters - the pool is open to the whole organization, whatever the task access filter says - and the
/// tenant is applied by hand; once taken, the task belongs to its taker like any task given to them.
/// </summary>
public sealed class TaskPoolService(CommercialWorkDbContext db, TaskManagementDbContext tasks, IUserDirectory users, TimeProvider clock) : ITaskPoolService
{
    private static Guid? Creator(TaskItem task) => task.OwnerUserId ?? task.CreatedByUserId;
    private static bool Open(TaskItem t) => !t.IsArchived && !t.IsSplit && t.Status != TaskItemStatus.Completed;

    public async Task<Result<IReadOnlyList<PoolTaskDto>>> ListAsync(Guid tenantId, Guid userId, string scope, CancellationToken ct)
    {
        if (scope is not ("open" or "posted" or "claimed")) return Result.Failure<IReadOnlyList<PoolTaskDto>>(Error.Validation("scope باید open، posted یا claimed باشد."));
        var query = db.PoolTasks.AsNoTracking().Where(p => p.TenantId == tenantId);
        query = scope switch
        {
            "open" => query.Where(p => p.ClaimedByUserId == null),
            "posted" => query.Where(p => p.PostedByUserId == userId),
            _ => query.Where(p => p.ClaimedByUserId == userId),
        };
        var rows = await query.Take(1000).ToListAsync(ct);
        return Result.Success(await ToDtosAsync(tenantId, rows, ct));
    }

    public async Task<Result<PoolTaskDto>> PostAsync(Guid tenantId, Guid userId, Guid taskId, CancellationToken ct)
    {
        var task = await LoadAsync(tenantId, taskId, ct);
        if (task is null) return Result.Failure<PoolTaskDto>(Error.NotFound("فعالیت پیدا نشد."));
        if (Creator(task) != userId) return Result.Failure<PoolTaskDto>(Error.Forbidden("فقط سازندهٔ فعالیت می‌تواند آن را در استخر بگذارد."));
        if (!Open(task)) return Result.Failure<PoolTaskDto>(Error.Validation("فعالیت خاتمه‌یافته، بایگانی‌شده یا تقسیم‌شده را نمی‌توان در استخر گذاشت."));
        // A task cannot be created without someone responsible, so the creator's own name on it does not count: posting takes it off.
        // Anyone else responsible means the task is already given to someone.
        var others = task.ResponsibleUserIds.Where(id => id != userId).Count();
        if (others > 0) return Result.Failure<PoolTaskDto>(Error.Validation("فعالیتی که مسئول دیگری دارد در استخر گذاشته نمی‌شود؛ ابتدا مسئول را بردارید."));

        var now = clock.GetUtcNow();
        if (task.ResponsibleUserIds.Count > 0 && await db.PoolTasks.AsNoTracking().AnyAsync(p => p.TaskId == taskId && p.ClaimedByUserId == null, ct))
            return Result.Failure<PoolTaskDto>(Error.Conflict("این فعالیت پیش‌تر در استخر گذاشته شده است."));
        var existing = await db.PoolTasks.AsNoTracking().FirstOrDefaultAsync(p => p.TaskId == taskId, ct);
        if (existing is not null && existing.ClaimedByUserId is null) return Result.Failure<PoolTaskDto>(Error.Conflict("این فعالیت پیش‌تر در استخر گذاشته شده است."));
        if (existing is null)
        {
            existing = new PoolTask { TaskId = taskId, TenantId = tenantId, PostedByUserId = userId, PostedAtUtc = now };
            db.PoolTasks.Add(existing);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                return Result.Failure<PoolTaskDto>(Error.Conflict("این فعالیت پیش‌تر در استخر گذاشته شده است."));
            }
            finally
            {
                db.Entry(existing).State = EntityState.Detached;
            }
        }
        else
        {
            // Taken before and since given back or reassigned: it goes up again.
            await db.PoolTasks.Where(p => p.TaskId == taskId && p.ClaimedByUserId != null).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.PostedByUserId, userId).SetProperty(p => p.PostedAtUtc, now)
                .SetProperty(p => p.ClaimedByUserId, (Guid?)null).SetProperty(p => p.ClaimedAtUtc, (DateTimeOffset?)null), ct);
            existing = await db.PoolTasks.AsNoTracking().FirstAsync(p => p.TaskId == taskId, ct);
        }

        if (task.ResponsibleUserIds.Count > 0)
        {
            task.SetResponsibleUsers([]);
            await tasks.SaveChangesAsync(ct);
        }

        return Result.Success((await ToDtosAsync(tenantId, [existing], ct)).Single());
    }

    public async Task<Result<PoolTaskDto>> CreateAsync(Guid tenantId, Guid userId, CreatePoolTaskRequest request, CancellationToken ct)
    {
        var title = request.Title?.Trim() ?? "";
        if (title.Length == 0) return Result.Failure<PoolTaskDto>(Error.Validation("عنوان فعالیت را بنویسید."));
        if (title.Length > 200) return Result.Failure<PoolTaskDto>(Error.Validation("عنوان فعالیت بیش از حد طولانی است."));
        if (request.Description is { Length: > 4000 }) return Result.Failure<PoolTaskDto>(Error.Validation("توضیح فعالیت بیش از حد طولانی است."));
        if (request.EstimatedMinutes is < 1 or > 100000) return Result.Failure<PoolTaskDto>(Error.Validation("برآورد زمان معتبر نیست."));
        if (request.DueDate < DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(TimeSpan.FromHours(3.5)).DateTime)) return Result.Failure<PoolTaskDto>(Error.Validation("مهلت نمی‌تواند در گذشته باشد."));
        var priority = Enum.TryParse<TaskPriority>(request.Priority, true, out var parsed) ? parsed : TaskPriority.Medium;
        if (!(await users.GetUsersAsync([userId], ct)).Any(u => u.IsActive && u.TenantId == tenantId)) return Result.Failure<PoolTaskDto>(Error.Forbidden("فقط کاربر فعال سازمان می‌تواند فعالیت بسازد."));

        // The task is the creator's (owner) with nobody responsible: it exists only in the pool until someone takes it.
        var task = new TaskItem(Guid.NewGuid(), tenantId, title, request.DueDate, priority, false, userId, string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim());
        task.SetEstimate(request.EstimatedMinutes);
        tasks.Tasks.Add(task);
        await tasks.SaveChangesAsync(ct);

        var now = clock.GetUtcNow();
        var row = new PoolTask { TaskId = task.Id, TenantId = tenantId, PostedByUserId = userId, PostedAtUtc = now };
        db.PoolTasks.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            // Nobody could take it, so it must not be left as a task nobody holds: remove it again.
            tasks.Tasks.Remove(task);
            await tasks.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            db.Entry(row).State = EntityState.Detached;
        }

        return Result.Success((await ToDtosAsync(tenantId, [row], ct)).Single());
    }

    public async Task<Result<ClaimResultDto>> ClaimAsync(Guid tenantId, Guid userId, Guid taskId, CancellationToken ct)
    {
        var task = await LoadAsync(tenantId, taskId, ct);
        var row = await db.PoolTasks.AsNoTracking().FirstOrDefaultAsync(p => p.TaskId == taskId && p.TenantId == tenantId, ct);
        if (task is null || row is null) return Result.Failure<ClaimResultDto>(Error.NotFound("این فعالیت در استخر نیست."));
        if (!Open(task)) return Result.Failure<ClaimResultDto>(Error.Validation("این فعالیت دیگر باز نیست."));
        if (row.ClaimedByUserId is not null) return Result.Failure<ClaimResultDto>(Error.Conflict("این فعالیت را شخص دیگری برداشته است."));
        if (task.ResponsibleUserIds.Count > 0) return Result.Failure<ClaimResultDto>(Error.Conflict("این فعالیت مسئول دارد."));
        if (!(await users.GetUsersAsync([userId], ct)).Any(u => u.IsActive && u.TenantId == tenantId)) return Result.Failure<ClaimResultDto>(Error.Forbidden("فقط کاربر فعال سازمان می‌تواند فعالیت بردارد."));

        var free = await FreeMinutesAsync(tenantId, userId, ct);
        var now = clock.GetUtcNow();
        // The first to flip the claim wins; a second person at the same moment changes nothing and is told so.
        var won = await db.PoolTasks.Where(p => p.TaskId == taskId && p.ClaimedByUserId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.ClaimedByUserId, userId).SetProperty(p => p.ClaimedAtUtc, now), ct);
        if (won == 0) return Result.Failure<ClaimResultDto>(Error.Conflict("این فعالیت را شخص دیگری برداشته است."));

        try
        {
            task.SetResponsibleUsers([userId]);
            await tasks.SaveChangesAsync(ct);
        }
        catch
        {
            // The task did not change hands, so it goes back to waiting.
            await db.PoolTasks.Where(p => p.TaskId == taskId).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.ClaimedByUserId, (Guid?)null).SetProperty(p => p.ClaimedAtUtc, (DateTimeOffset?)null), CancellationToken.None);
            throw;
        }

        row = await db.PoolTasks.AsNoTracking().FirstAsync(p => p.TaskId == taskId, ct);
        var dto = (await ToDtosAsync(tenantId, [row], ct)).Single();
        return Result.Success(new ClaimResultDto(dto, task.EstimatedMinutes is { } e && e > free, free));
    }

    public async Task<Result<PoolTaskDto>> ReleaseAsync(Guid tenantId, Guid userId, Guid taskId, CancellationToken ct)
    {
        var task = await LoadAsync(tenantId, taskId, ct);
        var row = await db.PoolTasks.AsNoTracking().FirstOrDefaultAsync(p => p.TaskId == taskId && p.TenantId == tenantId, ct);
        if (task is null || row is null || row.ClaimedByUserId != userId) return Result.Failure<PoolTaskDto>(Error.NotFound("فعالیت برداشته‌شده‌ای با این مشخصات پیدا نشد."));
        if (!Open(task)) return Result.Failure<PoolTaskDto>(Error.Validation("این فعالیت دیگر باز نیست."));
        // The task was given to someone else meanwhile: it is not the pool's any more and the taker is no longer responsible, so there is
        // nothing to give back - the entry simply leaves the taker's list.
        if (!task.ResponsibleUserIds.Contains(userId))
        {
            var dto = (await ToDtosAsync(tenantId, [row], ct)).Single();
            await db.PoolTasks.Where(p => p.TaskId == taskId && p.ClaimedByUserId == userId && task.ResponsibleUserIds.Count > 0).ExecuteDeleteAsync(ct);
            return Result.Success(dto);
        }

        // Others became responsible next to the taker: the taker just steps down and the task stays with the others.
        if (task.ResponsibleUserIds.Count > 1)
        {
            var dto = (await ToDtosAsync(tenantId, [row], ct)).Single();
            task.SetResponsibleUsers(task.ResponsibleUserIds.Where(id => id != userId));
            await tasks.SaveChangesAsync(ct);
            await db.PoolTasks.Where(p => p.TaskId == taskId && p.ClaimedByUserId == userId).ExecuteDeleteAsync(ct);
            return Result.Success(dto);
        }

        task.SetResponsibleUsers([]);
        await tasks.SaveChangesAsync(ct);
        await db.PoolTasks.Where(p => p.TaskId == taskId && p.ClaimedByUserId == userId).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.ClaimedByUserId, (Guid?)null).SetProperty(p => p.ClaimedAtUtc, (DateTimeOffset?)null), ct);
        row = await db.PoolTasks.AsNoTracking().FirstAsync(p => p.TaskId == taskId, ct);
        return Result.Success((await ToDtosAsync(tenantId, [row], ct)).Single());
    }

    public async Task<Result> WithdrawAsync(Guid tenantId, Guid userId, Guid taskId, CancellationToken ct)
    {
        var row = await db.PoolTasks.AsNoTracking().FirstOrDefaultAsync(p => p.TaskId == taskId && p.TenantId == tenantId, ct);
        if (row is null || row.PostedByUserId != userId) return Result.Failure(Error.NotFound("این فعالیت را شما در استخر نگذاشته‌اید."));
        var removed = await db.PoolTasks.Where(p => p.TaskId == taskId && p.ClaimedByUserId == null).ExecuteDeleteAsync(ct);
        return removed == 0 ? Result.Failure(Error.Conflict("این فعالیت را کسی برداشته است.")) : Result.Success();
    }

    private Task<TaskItem?> LoadAsync(Guid tenantId, Guid taskId, CancellationToken ct) =>
        tasks.Tasks.IgnoreQueryFilters().Include(t => t.Assignees).FirstOrDefaultAsync(t => t.Id == taskId && t.TenantId == tenantId, ct);

    /// <summary>A normal week less the estimated time still ahead on what the person already holds (what is logged is not counted again).</summary>
    private async Task<int> FreeMinutesAsync(Guid tenantId, Guid userId, CancellationToken ct)
    {
        var mine = await tasks.Tasks.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.TenantId == tenantId && t.ArchivedAtUtc == null && t.SplitAtUtc == null && t.Status != TaskItemStatus.Completed && t.EstimatedMinutes > 0)
            .Where(t => t.AssignedUserId == userId || t.Assignees.Any(a => a.IsResponsible && a.UserId == userId))
            .Select(t => new { t.Id, t.EstimatedMinutes })
            .Take(5000).ToListAsync(ct);
        var ids = mine.Select(t => t.Id).ToList();
        var logged = ids.Count == 0 ? new Dictionary<Guid, int>() : await tasks.TimeEntries.AsNoTracking()
            .Where(e => e.TenantId == tenantId && ids.Contains(e.TaskId))
            .GroupBy(e => e.TaskId).Select(g => new { TaskId = g.Key, Minutes = g.Sum(e => e.Minutes) })
            .ToDictionaryAsync(x => x.TaskId, x => x.Minutes, ct);
        var remaining = mine.Sum(t => Math.Max(0, (t.EstimatedMinutes ?? 0) - logged.GetValueOrDefault(t.Id)));
        return TimesheetService.DefaultWeeklyCapacityMinutes - remaining;
    }

    private async Task<IReadOnlyList<PoolTaskDto>> ToDtosAsync(Guid tenantId, IReadOnlyList<PoolTask> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.TaskId).ToList();
        var found = (await tasks.Tasks.IgnoreQueryFilters().AsNoTracking().Include(t => t.Assignees)
            .Where(t => t.TenantId == tenantId && ids.Contains(t.Id) && t.ArchivedAtUtc == null && t.SplitAtUtc == null && t.Status != TaskItemStatus.Completed)
            .ToListAsync(ct)).ToDictionary(t => t.Id);
        var shown = rows.Where(r => found.ContainsKey(r.TaskId)).OrderByDescending(r => r.PostedAtUtc).ToList();
        var userIds = shown.Select(r => r.PostedByUserId).Concat(shown.Select(r => r.ClaimedByUserId).OfType<Guid>()).Distinct().ToList();
        var names = userIds.Count == 0 ? [] : (await users.GetUsersAsync(userIds, ct)).ToDictionary(u => u.Id, u => u.DisplayName);
        return shown.Select(r =>
        {
            var t = found[r.TaskId];
            return new PoolTaskDto(t.Id, t.Title, t.Description, t.DueDate, t.Priority.ToString(), t.EstimatedMinutes,
                r.PostedByUserId, names.GetValueOrDefault(r.PostedByUserId), r.PostedAtUtc, r.ClaimedByUserId,
                r.ClaimedByUserId is { } c ? names.GetValueOrDefault(c) : null, r.ClaimedAtUtc,
                r.ClaimedByUserId is not { } who || t.ResponsibleUserIds.Contains(who));
        }).ToList();
    }
}
