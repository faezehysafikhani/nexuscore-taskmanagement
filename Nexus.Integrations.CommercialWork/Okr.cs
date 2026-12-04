using Microsoft.EntityFrameworkCore;
using Nexus.TaskManagement.Domain;
using Nexus.TaskManagement.Infrastructure;
using NexusCore.Application.Identity.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.Integrations.CommercialWork;

/// <param name="Progress">0..1; null while there is nothing to measure (no linked tasks yet).</param>
public sealed record KeyResultDto(
    Guid Id, Guid ObjectiveId, string Title, string Kind, double StartValue, double TargetValue, double CurrentValue, string? Unit,
    double? Progress, int LinkedTasks, int DoneTasks, IReadOnlyList<Guid> TaskIds);

/// <param name="ExpectedProgress">How much of the period has passed (0..1): progress below it means the objective is behind.</param>
public sealed record ObjectiveDto(
    Guid Id, string Title, string? Description, Guid OwnerUserId, string? OwnerName, DateOnly StartDate, DateOnly EndDate, string Status,
    double? Progress, double ExpectedProgress, bool CanEdit, IReadOnlyList<KeyResultDto> KeyResults);

public sealed record CheckInDto(Guid Id, double Value, string? Note, Guid UserId, string? UserName, DateTimeOffset AtUtc);

public sealed record SaveObjectiveRequest(string Title, string? Description, DateOnly StartDate, DateOnly EndDate, Guid? OwnerUserId);
public sealed record SaveKeyResultRequest(string Title, string? Kind, double StartValue, double TargetValue, string? Unit);
public sealed record CheckInRequest(double Value, string? Note);
public sealed record LinkTasksRequest(IReadOnlyList<Guid> TaskIds);

public interface IOkrService
{
    /// <param name="status">"active", "closed" or "all".</param>
    Task<Result<IReadOnlyList<ObjectiveDto>>> ListAsync(Guid tenantId, Guid userId, string status, bool mineOnly, CancellationToken ct);
    Task<Result<ObjectiveDto>> CreateObjectiveAsync(Guid tenantId, Guid userId, SaveObjectiveRequest request, CancellationToken ct);
    Task<Result<ObjectiveDto>> UpdateObjectiveAsync(Guid tenantId, Guid userId, Guid id, SaveObjectiveRequest request, CancellationToken ct);
    Task<Result<ObjectiveDto>> SetClosedAsync(Guid tenantId, Guid userId, Guid id, bool closed, CancellationToken ct);
    Task<Result> DeleteObjectiveAsync(Guid tenantId, Guid userId, Guid id, CancellationToken ct);
    Task<Result<ObjectiveDto>> AddKeyResultAsync(Guid tenantId, Guid userId, Guid objectiveId, SaveKeyResultRequest request, CancellationToken ct);
    Task<Result<ObjectiveDto>> UpdateKeyResultAsync(Guid tenantId, Guid userId, Guid id, SaveKeyResultRequest request, CancellationToken ct);
    Task<Result<ObjectiveDto>> DeleteKeyResultAsync(Guid tenantId, Guid userId, Guid id, CancellationToken ct);
    Task<Result<ObjectiveDto>> CheckInAsync(Guid tenantId, Guid userId, Guid keyResultId, CheckInRequest request, CancellationToken ct);
    Task<Result<IReadOnlyList<CheckInDto>>> CheckInsAsync(Guid tenantId, Guid keyResultId, CancellationToken ct);
    Task<Result<ObjectiveDto>> LinkTasksAsync(Guid tenantId, Guid userId, Guid keyResultId, LinkTasksRequest request, CancellationToken ct);
}

/// <summary>
/// Objectives and key results (OKR). Everyone of the organization can read them (that is the point of OKRs); only an objective's owner
/// or creator changes it. A key result is a number moving from a start to a target (updated by check-ins, which keep their history),
/// or the share of linked tasks that are done. Linking a task needs the task to be visible to the caller; the progress itself only
/// counts tasks (IgnoreQueryFilters, tenant applied by hand), so nothing about a task leaks through it.
/// </summary>
public sealed class OkrService(CommercialWorkDbContext db, TaskManagementDbContext tasks, IUserDirectory users, TimeProvider clock) : IOkrService
{
    private const int MaxLinkedTasks = 50, MaxKeyResults = 10, MaxYears = 3;

    private static Result<T> Fail<T>(Error error) => Result.Failure<T>(error);
    private DateOnly Today() => DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(TimeSpan.FromHours(3.5)).DateTime);

    public async Task<Result<IReadOnlyList<ObjectiveDto>>> ListAsync(Guid tenantId, Guid userId, string status, bool mineOnly, CancellationToken ct)
    {
        if (status is not ("active" or "closed" or "all")) return Fail<IReadOnlyList<ObjectiveDto>>(Error.Validation("status باید active، closed یا all باشد."));
        var query = db.Objectives.AsNoTracking().Where(o => o.TenantId == tenantId);
        if (status == "active") query = query.Where(o => o.Status == ObjectiveStatus.Active);
        if (status == "closed") query = query.Where(o => o.Status == ObjectiveStatus.Closed);
        if (mineOnly) query = query.Where(o => o.OwnerUserId == userId || o.CreatedByUserId == userId);
        var objectives = (await query.Take(500).ToListAsync(ct)).OrderByDescending(o => o.CreatedAtUtc).ToList();
        return Result.Success<IReadOnlyList<ObjectiveDto>>(await BuildAsync(tenantId, userId, objectives, ct));
    }

    public async Task<Result<ObjectiveDto>> CreateObjectiveAsync(Guid tenantId, Guid userId, SaveObjectiveRequest request, CancellationToken ct)
    {
        var check = await ValidateObjectiveAsync(tenantId, request, ct);
        if (check is not null) return Fail<ObjectiveDto>(check);
        var row = new Objective
        {
            Id = Guid.NewGuid(), TenantId = tenantId, Title = request.Title.Trim(), Description = Clean(request.Description),
            OwnerUserId = request.OwnerUserId ?? userId, CreatedByUserId = userId, StartDate = request.StartDate, EndDate = request.EndDate,
            Status = ObjectiveStatus.Active, CreatedAtUtc = clock.GetUtcNow(),
        };
        db.Objectives.Add(row);
        await db.SaveChangesAsync(ct);
        return Result.Success(await OneAsync(tenantId, userId, row.Id, ct));
    }

    public async Task<Result<ObjectiveDto>> UpdateObjectiveAsync(Guid tenantId, Guid userId, Guid id, SaveObjectiveRequest request, CancellationToken ct)
    {
        var row = await db.Objectives.FirstOrDefaultAsync(o => o.Id == id && o.TenantId == tenantId, ct);
        if (row is null) return Fail<ObjectiveDto>(Error.NotFound("هدف پیدا نشد."));
        if (!CanEdit(row, userId)) return Fail<ObjectiveDto>(Error.Forbidden("فقط مالک یا سازندهٔ هدف می‌تواند آن را ویرایش کند."));
        var check = await ValidateObjectiveAsync(tenantId, request, ct);
        if (check is not null) return Fail<ObjectiveDto>(check);
        row.Title = request.Title.Trim();
        row.Description = Clean(request.Description);
        row.StartDate = request.StartDate;
        row.EndDate = request.EndDate;
        if (request.OwnerUserId is { } owner) row.OwnerUserId = owner;
        await db.SaveChangesAsync(ct);
        return Result.Success(await OneAsync(tenantId, userId, id, ct));
    }

    public async Task<Result<ObjectiveDto>> SetClosedAsync(Guid tenantId, Guid userId, Guid id, bool closed, CancellationToken ct)
    {
        var row = await db.Objectives.FirstOrDefaultAsync(o => o.Id == id && o.TenantId == tenantId, ct);
        if (row is null) return Fail<ObjectiveDto>(Error.NotFound("هدف پیدا نشد."));
        if (!CanEdit(row, userId)) return Fail<ObjectiveDto>(Error.Forbidden("فقط مالک یا سازندهٔ هدف می‌تواند آن را ببندد یا باز کند."));
        row.Status = closed ? ObjectiveStatus.Closed : ObjectiveStatus.Active;
        await db.SaveChangesAsync(ct);
        return Result.Success(await OneAsync(tenantId, userId, id, ct));
    }

    public async Task<Result> DeleteObjectiveAsync(Guid tenantId, Guid userId, Guid id, CancellationToken ct)
    {
        var row = await db.Objectives.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id && o.TenantId == tenantId, ct);
        if (row is null) return Result.Failure(Error.NotFound("هدف پیدا نشد."));
        if (!CanEdit(row, userId)) return Result.Failure(Error.Forbidden("فقط مالک یا سازندهٔ هدف می‌تواند آن را حذف کند."));
        var krIds = await db.KeyResults.Where(k => k.ObjectiveId == id).Select(k => k.Id).ToListAsync(ct);
        await db.KeyResultTasks.Where(l => krIds.Contains(l.KeyResultId)).ExecuteDeleteAsync(ct);
        await db.KeyResultCheckIns.Where(c => krIds.Contains(c.KeyResultId)).ExecuteDeleteAsync(ct);
        await db.KeyResults.Where(k => k.ObjectiveId == id).ExecuteDeleteAsync(ct);
        await db.Objectives.Where(o => o.Id == id).ExecuteDeleteAsync(ct);
        return Result.Success();
    }

    public async Task<Result<ObjectiveDto>> AddKeyResultAsync(Guid tenantId, Guid userId, Guid objectiveId, SaveKeyResultRequest request, CancellationToken ct)
    {
        var objective = await db.Objectives.AsNoTracking().FirstOrDefaultAsync(o => o.Id == objectiveId && o.TenantId == tenantId, ct);
        if (objective is null) return Fail<ObjectiveDto>(Error.NotFound("هدف پیدا نشد."));
        if (!CanEdit(objective, userId)) return Fail<ObjectiveDto>(Error.Forbidden("فقط مالک یا سازندهٔ هدف می‌تواند نتیجهٔ کلیدی اضافه کند."));
        if (objective.Status == ObjectiveStatus.Closed) return Fail<ObjectiveDto>(Error.Validation("هدف بسته است."));
        if (await db.KeyResults.CountAsync(k => k.ObjectiveId == objectiveId, ct) >= MaxKeyResults) return Fail<ObjectiveDto>(Error.Validation($"هر هدف حداکثر {MaxKeyResults} نتیجهٔ کلیدی دارد."));
        var kind = ParseKind(request.Kind);
        var check = ValidateKeyResult(request, kind);
        if (check is not null) return Fail<ObjectiveDto>(check);
        db.KeyResults.Add(new KeyResult
        {
            Id = Guid.NewGuid(), TenantId = tenantId, ObjectiveId = objectiveId, Title = request.Title.Trim(), Kind = kind,
            StartValue = kind == KeyResultKind.Metric ? request.StartValue : 0, TargetValue = kind == KeyResultKind.Metric ? request.TargetValue : 1,
            CurrentValue = kind == KeyResultKind.Metric ? request.StartValue : 0, Unit = Clean(request.Unit), CreatedAtUtc = clock.GetUtcNow(),
        });
        await db.SaveChangesAsync(ct);
        return Result.Success(await OneAsync(tenantId, userId, objectiveId, ct));
    }

    public async Task<Result<ObjectiveDto>> UpdateKeyResultAsync(Guid tenantId, Guid userId, Guid id, SaveKeyResultRequest request, CancellationToken ct)
    {
        var (kr, objective) = await FindAsync(tenantId, id, ct);
        if (kr is null || objective is null) return Fail<ObjectiveDto>(Error.NotFound("نتیجهٔ کلیدی پیدا نشد."));
        if (!CanEdit(objective, userId)) return Fail<ObjectiveDto>(Error.Forbidden("فقط مالک یا سازندهٔ هدف می‌تواند نتیجهٔ کلیدی را ویرایش کند."));
        var check = ValidateKeyResult(request, kr.Kind);
        if (check is not null) return Fail<ObjectiveDto>(check);
        kr.Title = request.Title.Trim();
        kr.Unit = Clean(request.Unit);
        if (kr.Kind == KeyResultKind.Metric)
        {
            kr.StartValue = request.StartValue;
            kr.TargetValue = request.TargetValue;
        }

        await db.SaveChangesAsync(ct);
        return Result.Success(await OneAsync(tenantId, userId, objective.Id, ct));
    }

    public async Task<Result<ObjectiveDto>> DeleteKeyResultAsync(Guid tenantId, Guid userId, Guid id, CancellationToken ct)
    {
        var (kr, objective) = await FindAsync(tenantId, id, ct);
        if (kr is null || objective is null) return Fail<ObjectiveDto>(Error.NotFound("نتیجهٔ کلیدی پیدا نشد."));
        if (!CanEdit(objective, userId)) return Fail<ObjectiveDto>(Error.Forbidden("فقط مالک یا سازندهٔ هدف می‌تواند نتیجهٔ کلیدی را حذف کند."));
        await db.KeyResultTasks.Where(l => l.KeyResultId == id).ExecuteDeleteAsync(ct);
        await db.KeyResultCheckIns.Where(c => c.KeyResultId == id).ExecuteDeleteAsync(ct);
        await db.KeyResults.Where(k => k.Id == id).ExecuteDeleteAsync(ct);
        return Result.Success(await OneAsync(tenantId, userId, objective.Id, ct));
    }

    public async Task<Result<ObjectiveDto>> CheckInAsync(Guid tenantId, Guid userId, Guid keyResultId, CheckInRequest request, CancellationToken ct)
    {
        var (kr, objective) = await FindAsync(tenantId, keyResultId, ct);
        if (kr is null || objective is null) return Fail<ObjectiveDto>(Error.NotFound("نتیجهٔ کلیدی پیدا نشد."));
        if (!CanEdit(objective, userId)) return Fail<ObjectiveDto>(Error.Forbidden("فقط مالک یا سازندهٔ هدف می‌تواند مقدار را ثبت کند."));
        if (kr.Kind != KeyResultKind.Metric) return Fail<ObjectiveDto>(Error.Validation("پیشرفت این نتیجه از روی فعالیت‌های پیوندخورده محاسبه می‌شود."));
        if (objective.Status == ObjectiveStatus.Closed) return Fail<ObjectiveDto>(Error.Validation("هدف بسته است."));
        if (!double.IsFinite(request.Value) || Math.Abs(request.Value) > 1e12) return Fail<ObjectiveDto>(Error.Validation("مقدار معتبر نیست."));
        if (request.Note is { Length: > 1000 }) return Fail<ObjectiveDto>(Error.Validation("توضیح بیش از حد طولانی است."));
        kr.CurrentValue = request.Value;
        db.KeyResultCheckIns.Add(new KeyResultCheckIn { Id = Guid.NewGuid(), TenantId = tenantId, KeyResultId = kr.Id, Value = request.Value, Note = Clean(request.Note), UserId = userId, AtUtc = clock.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        return Result.Success(await OneAsync(tenantId, userId, objective.Id, ct));
    }

    public async Task<Result<IReadOnlyList<CheckInDto>>> CheckInsAsync(Guid tenantId, Guid keyResultId, CancellationToken ct)
    {
        var (kr, _) = await FindAsync(tenantId, keyResultId, ct);
        if (kr is null) return Fail<IReadOnlyList<CheckInDto>>(Error.NotFound("نتیجهٔ کلیدی پیدا نشد."));
        var rows = (await db.KeyResultCheckIns.AsNoTracking().Where(c => c.KeyResultId == keyResultId).Take(500).ToListAsync(ct)).OrderByDescending(c => c.AtUtc).ToList();
        var names = await NamesAsync(rows.Select(r => r.UserId), ct);
        return Result.Success<IReadOnlyList<CheckInDto>>(rows.Select(r => new CheckInDto(r.Id, r.Value, r.Note, r.UserId, names.GetValueOrDefault(r.UserId), r.AtUtc)).ToList());
    }

    public async Task<Result<ObjectiveDto>> LinkTasksAsync(Guid tenantId, Guid userId, Guid keyResultId, LinkTasksRequest request, CancellationToken ct)
    {
        var (kr, objective) = await FindAsync(tenantId, keyResultId, ct);
        if (kr is null || objective is null) return Fail<ObjectiveDto>(Error.NotFound("نتیجهٔ کلیدی پیدا نشد."));
        if (!CanEdit(objective, userId)) return Fail<ObjectiveDto>(Error.Forbidden("فقط مالک یا سازندهٔ هدف می‌تواند فعالیت پیوند بزند."));
        if (kr.Kind != KeyResultKind.Tasks) return Fail<ObjectiveDto>(Error.Validation("این نتیجه عددی است؛ پیشرفتش را با ثبت مقدار تغییر دهید."));
        if (objective.Status == ObjectiveStatus.Closed) return Fail<ObjectiveDto>(Error.Validation("هدف بسته است."));
        var wanted = (request.TaskIds ?? []).Distinct().ToList();
        if (wanted.Count > MaxLinkedTasks) return Fail<ObjectiveDto>(Error.Validation($"حداکثر {MaxLinkedTasks} فعالیت را می‌توان پیوند زد."));

        // A task can be linked only by someone who can see it (the task access filter applies here).
        var existing = (await db.KeyResultTasks.Where(l => l.KeyResultId == keyResultId).Select(l => l.TaskId).ToListAsync(ct)).ToHashSet();
        var added = wanted.Where(t => !existing.Contains(t)).ToList();
        if (added.Count > 0)
        {
            var visible = await tasks.Tasks.AsNoTracking().Where(t => t.TenantId == tenantId && added.Contains(t.Id)).CountAsync(ct);
            if (visible != added.Count) return Fail<ObjectiveDto>(Error.Validation("یکی از فعالیت‌ها پیدا نشد یا به آن دسترسی ندارید."));
        }

        await db.KeyResultTasks.Where(l => l.KeyResultId == keyResultId && !wanted.Contains(l.TaskId)).ExecuteDeleteAsync(ct);
        db.KeyResultTasks.AddRange(added.Select(t => new KeyResultTask { KeyResultId = keyResultId, TaskId = t, TenantId = tenantId }));
        await db.SaveChangesAsync(ct);
        return Result.Success(await OneAsync(tenantId, userId, objective.Id, ct));
    }

    // ------------------------------------------------------------------ helpers

    private static bool CanEdit(Objective o, Guid userId) => o.OwnerUserId == userId || o.CreatedByUserId == userId;
    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    private static KeyResultKind ParseKind(string? kind) => string.Equals(kind, "Tasks", StringComparison.OrdinalIgnoreCase) ? KeyResultKind.Tasks : KeyResultKind.Metric;

    private async Task<(KeyResult? Kr, Objective? Objective)> FindAsync(Guid tenantId, Guid keyResultId, CancellationToken ct)
    {
        var kr = await db.KeyResults.FirstOrDefaultAsync(k => k.Id == keyResultId && k.TenantId == tenantId, ct);
        var objective = kr is null ? null : await db.Objectives.AsNoTracking().FirstOrDefaultAsync(o => o.Id == kr.ObjectiveId && o.TenantId == tenantId, ct);
        return (kr, objective);
    }

    private async Task<Error?> ValidateObjectiveAsync(Guid tenantId, SaveObjectiveRequest r, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(r.Title)) return Error.Validation("عنوان هدف را بنویسید.");
        if (r.Title.Trim().Length > 300) return Error.Validation("عنوان هدف بیش از حد طولانی است.");
        if (r.Description is { Length: > 2000 }) return Error.Validation("توضیح هدف بیش از حد طولانی است.");
        if (r.EndDate < r.StartDate) return Error.Validation("پایان دوره باید بعد از شروع آن باشد.");
        if (r.EndDate > r.StartDate.AddYears(MaxYears)) return Error.Validation($"دورهٔ هدف بیش از {MaxYears} سال نمی‌تواند باشد.");
        if (r.OwnerUserId is { } owner && !(await users.GetUsersAsync([owner], ct)).Any(u => u.IsActive && u.TenantId == tenantId)) return Error.Validation("مالک هدف کاربر فعال این سازمان نیست.");
        return null;
    }

    private static Error? ValidateKeyResult(SaveKeyResultRequest r, KeyResultKind kind)
    {
        if (string.IsNullOrWhiteSpace(r.Title)) return Error.Validation("عنوان نتیجهٔ کلیدی را بنویسید.");
        if (r.Title.Trim().Length > 300) return Error.Validation("عنوان نتیجهٔ کلیدی بیش از حد طولانی است.");
        if (r.Unit is { Length: > 30 }) return Error.Validation("واحد بیش از حد طولانی است.");
        if (kind != KeyResultKind.Metric) return null;
        if (!double.IsFinite(r.StartValue) || !double.IsFinite(r.TargetValue) || Math.Abs(r.StartValue) > 1e12 || Math.Abs(r.TargetValue) > 1e12) return Error.Validation("مقدار شروع یا هدف معتبر نیست.");
        if (r.StartValue == r.TargetValue) return Error.Validation("مقدار هدف باید با مقدار شروع فرق کند.");
        return null;
    }

    private async Task<ObjectiveDto> OneAsync(Guid tenantId, Guid userId, Guid id, CancellationToken ct) =>
        (await BuildAsync(tenantId, userId, [await db.Objectives.AsNoTracking().FirstAsync(o => o.Id == id, ct)], ct)).Single();

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToList();
        return distinct.Count == 0 ? [] : (await users.GetUsersAsync(distinct, ct)).ToDictionary(u => u.Id, u => u.DisplayName);
    }

    private async Task<IReadOnlyList<ObjectiveDto>> BuildAsync(Guid tenantId, Guid userId, List<Objective> objectives, CancellationToken ct)
    {
        var objectiveIds = objectives.Select(o => o.Id).ToList();
        var krs = objectiveIds.Count == 0 ? [] : await db.KeyResults.AsNoTracking().Where(k => objectiveIds.Contains(k.ObjectiveId)).ToListAsync(ct);
        var krIds = krs.Select(k => k.Id).ToList();
        var links = krIds.Count == 0 ? [] : await db.KeyResultTasks.AsNoTracking().Where(l => krIds.Contains(l.KeyResultId)).ToListAsync(ct);

        // Progress of task-based results counts the linked tasks that are still real (not archived or split away) and how many are done.
        var linkedIds = links.Select(l => l.TaskId).Distinct().ToList();
        var state = linkedIds.Count == 0 ? new Dictionary<Guid, bool>() : (await tasks.Tasks.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.TenantId == tenantId && linkedIds.Contains(t.Id) && t.ArchivedAtUtc == null && t.SplitAtUtc == null)
            .Select(t => new { t.Id, Done = t.Status == TaskItemStatus.Completed }).ToListAsync(ct)).ToDictionary(t => t.Id, t => t.Done);

        var today = Today();
        var names = await NamesAsync(objectives.Select(o => o.OwnerUserId), ct);
        return objectives.Select(o =>
        {
            var results = krs.Where(k => k.ObjectiveId == o.Id).OrderBy(k => k.CreatedAtUtc).Select(k =>
            {
                var ids = links.Where(l => l.KeyResultId == k.Id).Select(l => l.TaskId).ToList();
                var live = ids.Where(state.ContainsKey).ToList();
                var done = live.Count(t => state[t]);
                double? progress = k.Kind == KeyResultKind.Tasks
                    ? live.Count == 0 ? null : (double)done / live.Count
                    : Math.Clamp((k.CurrentValue - k.StartValue) / (k.TargetValue - k.StartValue), 0, 1);
                return new KeyResultDto(k.Id, k.ObjectiveId, k.Title, k.Kind.ToString(), k.StartValue, k.TargetValue, k.CurrentValue, k.Unit,
                    progress is { } p ? Math.Round(p, 4) : null, live.Count, done, ids);
            }).ToList();
            var measured = results.Where(r => r.Progress is not null).ToList();
            var span = Math.Max(1, o.EndDate.DayNumber - o.StartDate.DayNumber);
            return new ObjectiveDto(o.Id, o.Title, o.Description, o.OwnerUserId, names.GetValueOrDefault(o.OwnerUserId), o.StartDate, o.EndDate, o.Status.ToString(),
                measured.Count == 0 ? null : Math.Round(measured.Average(r => r.Progress!.Value), 4),
                Math.Round(Math.Clamp((double)(today.DayNumber - o.StartDate.DayNumber) / span, 0, 1), 4), CanEdit(o, userId), results);
        }).ToList();
    }
}
