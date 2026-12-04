using Microsoft.EntityFrameworkCore;
using Nexus.TaskManagement.Application;
using Nexus.TaskManagement.Domain;
using NexusCore.Application.Identity.Interfaces;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.Integrations.CommercialWork;

public sealed record ExtensionRequestDto(
    Guid Id, Guid TaskId, string TaskTitle, Guid RequestedByUserId, string? RequestedByName, Guid? DecisionMakerUserId, string? DecisionMakerName,
    DateOnly CurrentDueDate, DateOnly RequestedDueDate, string Reason, string Status, DateOnly? ApprovedDueDate, string? DecisionNote,
    DateTimeOffset CreatedAtUtc, DateTimeOffset? DecidedAtUtc);

public sealed record CreateExtensionRequest(Guid TaskId, DateOnly RequestedDueDate, string Reason);
public sealed record DecideExtensionRequest(string? Note, DateOnly? ApprovedDueDate);

public interface IDeadlineExtensionService
{
    Task<Result<ExtensionRequestDto>> CreateAsync(Guid tenantId, Guid userId, CreateExtensionRequest request, CancellationToken ct);
    Task<Result<ExtensionRequestDto>> ApproveAsync(Guid tenantId, Guid userId, Guid id, DecideExtensionRequest request, CancellationToken ct);
    Task<Result<ExtensionRequestDto>> RejectAsync(Guid tenantId, Guid userId, Guid id, DecideExtensionRequest request, CancellationToken ct);
    Task<Result<ExtensionRequestDto>> CancelAsync(Guid tenantId, Guid userId, Guid id, CancellationToken ct);
    /// <param name="scope">"mine": requests the caller made. "decide": requests for tasks the caller created.</param>
    Task<Result<IReadOnlyList<ExtensionRequestDto>>> ListAsync(Guid tenantId, Guid userId, string scope, bool pendingOnly, CancellationToken ct);
    Task<Result<IReadOnlyList<ExtensionRequestDto>>> ForTaskAsync(Guid tenantId, Guid userId, Guid taskId, CancellationToken ct);
}

/// <summary>
/// A responsible person asks for more time; the person who created the task decides. The request lives in the commercial
/// edition's own table; approving moves the task's due date through the task itself (so its history and notices work as for any
/// other change). One open request per task, enforced by the database as well.
/// </summary>
public sealed class DeadlineExtensionService(
    CommercialWorkDbContext db,
    ITaskRepository tasks,
    ITaskManagementUnitOfWork tasksUnitOfWork,
    ITaskActivityService activity,
    IUserDirectory users,
    TimeProvider clock) : IDeadlineExtensionService
{
    private const int MaxDaysAhead = 365;

    /// <summary>The person who decides: the owner the task was given to, else whoever created it.</summary>
    private static Guid? Creator(TaskItem task) => task.OwnerUserId ?? task.CreatedByUserId;

    public async Task<Result<ExtensionRequestDto>> CreateAsync(Guid tenantId, Guid userId, CreateExtensionRequest request, CancellationToken ct)
    {
        var reason = request.Reason?.Trim() ?? "";
        if (reason.Length == 0) return Result.Failure<ExtensionRequestDto>(Error.Validation("دلیل درخواست مهلت را بنویسید."));
        if (reason.Length > 1000) return Result.Failure<ExtensionRequestDto>(Error.Validation("دلیل درخواست بیش از حد طولانی است."));

        var task = await tasks.GetByIdAsync(tenantId, request.TaskId, ct);
        if (task is null) return Result.Failure<ExtensionRequestDto>(Error.NotFound("فعالیت پیدا نشد."));
        if (!task.IsResponsible(userId)) return Result.Failure<ExtensionRequestDto>(Error.Forbidden("فقط مسئول فعالیت می‌تواند مهلت بیشتر بخواهد."));
        if (task.IsArchived || task.IsSplit || task.Status == TaskItemStatus.Completed) return Result.Failure<ExtensionRequestDto>(Error.Validation("برای فعالیت خاتمه‌یافته یا بایگانی‌شده مهلت نمی‌توان خواست."));
        if (Creator(task) is not { } creator) return Result.Failure<ExtensionRequestDto>(Error.Validation("سازندهٔ این فعالیت مشخص نیست؛ مهلت را از مدیر بخواهید."));
        if (creator == userId) return Result.Failure<ExtensionRequestDto>(Error.Validation("سازندهٔ فعالیت خودتان هستید؛ مهلت را مستقیم تغییر دهید."));
        if (request.RequestedDueDate <= task.DueDate) return Result.Failure<ExtensionRequestDto>(Error.Validation("تاریخ درخواستی باید بعد از مهلت فعلی باشد."));
        if (request.RequestedDueDate > task.DueDate.AddDays(MaxDaysAhead)) return Result.Failure<ExtensionRequestDto>(Error.Validation("تاریخ درخواستی بیش از یک سال بعد از مهلت فعلی است."));
        if (await db.ExtensionRequests.AnyAsync(r => r.TaskId == task.Id && r.Status == ExtensionStatus.Pending, ct))
            return Result.Failure<ExtensionRequestDto>(Error.Conflict("برای این فعالیت یک درخواست در انتظار پاسخ وجود دارد."));

        var row = new DeadlineExtensionRequest
        {
            Id = Guid.NewGuid(), TenantId = tenantId, TaskId = task.Id, RequestedByUserId = userId,
            CurrentDueDate = task.DueDate, RequestedDueDate = request.RequestedDueDate, Reason = reason,
            Status = ExtensionStatus.Pending, CreatedAtUtc = clock.GetUtcNow(),
        };
        db.ExtensionRequests.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The database's one-open-request rule: someone else's request got there first.
            return Result.Failure<ExtensionRequestDto>(Error.Conflict("برای این فعالیت یک درخواست در انتظار پاسخ وجود دارد."));
        }

        await activity.RecordAsync(task.Id, "Deadline extension requested", $"{task.DueDate:yyyy-MM-dd} -> {row.RequestedDueDate:yyyy-MM-dd}: {reason}", ct);
        return Result.Success(await ToDtoAsync(row, task.Title, creator, ct));
    }

    public Task<Result<ExtensionRequestDto>> ApproveAsync(Guid tenantId, Guid userId, Guid id, DecideExtensionRequest request, CancellationToken ct) =>
        DecideAsync(tenantId, userId, id, request, approve: true, ct);

    public Task<Result<ExtensionRequestDto>> RejectAsync(Guid tenantId, Guid userId, Guid id, DecideExtensionRequest request, CancellationToken ct) =>
        DecideAsync(tenantId, userId, id, request, approve: false, ct);

    private async Task<Result<ExtensionRequestDto>> DecideAsync(Guid tenantId, Guid userId, Guid id, DecideExtensionRequest request, bool approve, CancellationToken ct)
    {
        var row = await db.ExtensionRequests.FirstOrDefaultAsync(r => r.Id == id && r.TenantId == tenantId, ct);
        if (row is null) return Result.Failure<ExtensionRequestDto>(Error.NotFound("درخواست پیدا نشد."));
        var task = await tasks.GetByIdAsync(tenantId, row.TaskId, ct);
        // A task the caller cannot see is not theirs to decide on, and is not revealed either.
        if (task is null || Creator(task) != userId) return Result.Failure<ExtensionRequestDto>(Error.NotFound("درخواست پیدا نشد."));
        if (row.Status != ExtensionStatus.Pending) return Result.Failure<ExtensionRequestDto>(Error.Conflict("این درخواست پیش‌تر پاسخ داده شده است."));

        var note = request.Note?.Trim();
        if (note is { Length: > 1000 }) return Result.Failure<ExtensionRequestDto>(Error.Validation("توضیح بیش از حد طولانی است."));
        if (!approve && string.IsNullOrEmpty(note)) return Result.Failure<ExtensionRequestDto>(Error.Validation("دلیل رد درخواست را بنویسید."));

        var approvedDate = row.RequestedDueDate;
        if (approve)
        {
            if (task.IsArchived || task.IsSplit || task.Status == TaskItemStatus.Completed) return Result.Failure<ExtensionRequestDto>(Error.Validation("این فعالیت دیگر باز نیست."));
            approvedDate = request.ApprovedDueDate ?? row.RequestedDueDate;
            if (approvedDate <= task.DueDate) return Result.Failure<ExtensionRequestDto>(Error.Validation("تاریخ تأییدشده باید بعد از مهلت فعلی باشد."));
            if (approvedDate > row.RequestedDueDate) return Result.Failure<ExtensionRequestDto>(Error.Validation("تاریخ تأییدشده نمی‌تواند بعد از تاریخ درخواستی باشد."));
        }

        // Whoever flips the status first decides: a second decision (or a cancel) at the same time finds it already changed.
        var now = clock.GetUtcNow();
        var status = approve ? ExtensionStatus.Approved : ExtensionStatus.Rejected;
        var changed = await db.ExtensionRequests.Where(r => r.Id == id && r.Status == ExtensionStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, status)
                .SetProperty(r => r.DecidedByUserId, userId)
                .SetProperty(r => r.DecidedAtUtc, now)
                .SetProperty(r => r.DecisionNote, note)
                .SetProperty(r => r.ApprovedDueDate, approve ? approvedDate : (DateOnly?)null), ct);
        if (changed == 0) return Result.Failure<ExtensionRequestDto>(Error.Conflict("این درخواست پیش‌تر پاسخ داده شده است."));

        if (approve)
        {
            try
            {
                var previous = task.ResponsibleUserIds.ToList();
                var previousDue = task.DueDate;
                var previousTime = task.DueTime;
                task.UpdateDetails(task.Title, task.Description, approvedDate, task.Priority, task.AssignedUserId, task.AssignedUserGroupId, task.AllowAssigneeStatusUpdate);
                task.RecordAssignmentAndDueChanges(previous, previousDue, previousTime, userId);
                await tasksUnitOfWork.SaveChangesAsync(ct);
            }
            catch
            {
                // The date did not move, so the request must not read as approved.
                await db.ExtensionRequests.Where(r => r.Id == id).ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, ExtensionStatus.Pending)
                    .SetProperty(r => r.DecidedByUserId, (Guid?)null)
                    .SetProperty(r => r.DecidedAtUtc, (DateTimeOffset?)null)
                    .SetProperty(r => r.ApprovedDueDate, (DateOnly?)null), CancellationToken.None);
                throw;
            }
        }

        await activity.RecordAsync(task.Id, approve ? "Deadline extension approved" : "Deadline extension rejected",
            approve ? $"{row.CurrentDueDate:yyyy-MM-dd} -> {approvedDate:yyyy-MM-dd}" : note, ct);
        row = await db.ExtensionRequests.AsNoTracking().FirstAsync(r => r.Id == id, ct);
        return Result.Success(await ToDtoAsync(row, task.Title, userId, ct));
    }

    public async Task<Result<ExtensionRequestDto>> CancelAsync(Guid tenantId, Guid userId, Guid id, CancellationToken ct)
    {
        var row = await db.ExtensionRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id && r.TenantId == tenantId && r.RequestedByUserId == userId, ct);
        if (row is null) return Result.Failure<ExtensionRequestDto>(Error.NotFound("درخواست پیدا نشد."));
        var changed = await db.ExtensionRequests.Where(r => r.Id == id && r.Status == ExtensionStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, ExtensionStatus.Cancelled).SetProperty(r => r.DecidedAtUtc, clock.GetUtcNow()), ct);
        if (changed == 0) return Result.Failure<ExtensionRequestDto>(Error.Conflict("این درخواست پیش‌تر پاسخ داده شده است."));
        row = await db.ExtensionRequests.AsNoTracking().FirstAsync(r => r.Id == id, ct);
        var task = await tasks.GetByIdAsync(tenantId, row.TaskId, ct);
        return Result.Success(await ToDtoAsync(row, task?.Title ?? "", task is null ? null : Creator(task), ct));
    }

    public async Task<Result<IReadOnlyList<ExtensionRequestDto>>> ListAsync(Guid tenantId, Guid userId, string scope, bool pendingOnly, CancellationToken ct)
    {
        if (scope is not ("mine" or "decide")) return Result.Failure<IReadOnlyList<ExtensionRequestDto>>(Error.Validation("scope باید mine یا decide باشد."));
        var query = db.ExtensionRequests.AsNoTracking().Where(r => r.TenantId == tenantId);
        if (pendingOnly) query = query.Where(r => r.Status == ExtensionStatus.Pending);
        if (scope == "mine") query = query.Where(r => r.RequestedByUserId == userId);
        var rows = (await query.Take(2000).ToListAsync(ct)).OrderByDescending(r => r.CreatedAtUtc).ToList();
        return Result.Success(await ToDtosAsync(tenantId, rows, scope == "decide" ? userId : null, ct));
    }

    public async Task<Result<IReadOnlyList<ExtensionRequestDto>>> ForTaskAsync(Guid tenantId, Guid userId, Guid taskId, CancellationToken ct)
    {
        // Only for a task the caller can see.
        if (await tasks.GetByIdAsync(tenantId, taskId, ct) is null) return Result.Failure<IReadOnlyList<ExtensionRequestDto>>(Error.NotFound("فعالیت پیدا نشد."));
        var rows = (await db.ExtensionRequests.AsNoTracking().Where(r => r.TenantId == tenantId && r.TaskId == taskId).Take(200).ToListAsync(ct)).OrderByDescending(r => r.CreatedAtUtc).ToList();
        return Result.Success(await ToDtosAsync(tenantId, rows, null, ct));
    }

    private async Task<IReadOnlyList<ExtensionRequestDto>> ToDtosAsync(Guid tenantId, List<DeadlineExtensionRequest> rows, Guid? onlyDecidedBy, CancellationToken ct)
    {
        var taskIds = rows.Select(r => r.TaskId).Distinct().ToList();
        var found = new Dictionary<Guid, (string Title, Guid? Creator)>();
        foreach (var taskId in taskIds)
        {
            if (await tasks.GetByIdAsync(tenantId, taskId, ct) is { } t) found[taskId] = (t.Title, Creator(t));
        }

        var visible = rows.Where(r => found.ContainsKey(r.TaskId) && (onlyDecidedBy is null || found[r.TaskId].Creator == onlyDecidedBy)).ToList();
        var names = await NamesAsync(visible.Select(r => r.RequestedByUserId).Concat(visible.Select(r => found[r.TaskId].Creator).OfType<Guid>()), ct);
        return visible.Select(r => Map(r, found[r.TaskId].Title, found[r.TaskId].Creator, names)).ToList();
    }

    private async Task<ExtensionRequestDto> ToDtoAsync(DeadlineExtensionRequest row, string title, Guid? decisionMaker, CancellationToken ct) =>
        Map(row, title, decisionMaker, await NamesAsync(new[] { row.RequestedByUserId }.Concat(decisionMaker is { } d ? [d] : []), ct));

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToList();
        return distinct.Count == 0 ? [] : (await users.GetUsersAsync(distinct, ct)).ToDictionary(u => u.Id, u => u.DisplayName);
    }

    private static ExtensionRequestDto Map(DeadlineExtensionRequest r, string title, Guid? maker, Dictionary<Guid, string> names) => new(
        r.Id, r.TaskId, title, r.RequestedByUserId, names.GetValueOrDefault(r.RequestedByUserId), maker, maker is { } m ? names.GetValueOrDefault(m) : null,
        r.CurrentDueDate, r.RequestedDueDate, r.Reason, r.Status.ToString(), r.ApprovedDueDate, r.DecisionNote, r.CreatedAtUtc, r.DecidedAtUtc);
}
