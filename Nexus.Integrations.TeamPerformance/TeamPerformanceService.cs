using Microsoft.EntityFrameworkCore;
using Nexus.OrgStructure.Application;
using Nexus.OrgStructure.Application.Dtos;
using Nexus.TaskManagement.Domain;
using Nexus.TaskManagement.Infrastructure;
using NexusCore.Infrastructure.Persistence;
using NexusCore.SharedKernel.Results;

namespace Nexus.Integrations.TeamPerformance;

/// <summary>
/// How the people below a manager are doing, and which of their open tasks need the manager. Like the task reports and the team
/// capacity, it reads with IgnoreQueryFilters (the task access filter would hide the subordinates' tasks) and applies the tenant and
/// the subordinate rule itself: nobody sees anyone but their own subordinates. Read-only.
/// </summary>
public sealed class TeamPerformanceService(TaskManagementDbContext db, NexusCoreDbContext core, IOrgStructureService orgStructure) : ITeamPerformanceService
{
    private const int Ceiling = 20000;
    internal const string ReturnedAction = "Review rejected - back to work";

    private static DateOnly IranDay(DateTimeOffset moment) => DateOnly.FromDateTime(moment.ToOffset(TimeSpan.FromHours(3.5)).DateTime);

    private async Task<List<SubordinateDto>> BelowAsync(Guid tenantId, Guid userId, bool indirect, CancellationToken ct) =>
        ((await orgStructure.GetSubordinatesAsync(tenantId, userId, indirect, ct)).Value ?? [])
            .Where(s => s.IsActive && s.UserId != userId)
            .GroupBy(s => s.UserId).Select(g => g.OrderBy(s => s.Depth).First()).ToList();

    private sealed record Row(Guid Id, string Title, Guid? AssignedUserId, List<Guid> Responsible, DateOnly DueDate, TaskItemStatus Status,
        DateTimeOffset? Done, DateTimeOffset? ModifiedAtUtc, DateTimeOffset CreatedAtUtc, DateTimeOffset? ReviewSubmittedAtUtc, bool InReview)
    {
        public IEnumerable<Guid> People() => Responsible.Append(AssignedUserId ?? Guid.Empty).Where(id => id != Guid.Empty).Distinct();
    }

    private IQueryable<TaskItem> OfPeople(Guid tenantId, List<Guid> ids) =>
        db.Tasks.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.TenantId == tenantId && t.ArchivedAtUtc == null && t.SplitAtUtc == null)
            .Where(t => (t.AssignedUserId != null && ids.Contains(t.AssignedUserId.Value)) || t.Assignees.Any(a => a.IsResponsible && ids.Contains(a.UserId)));

    private static IQueryable<Row> Project(IQueryable<TaskItem> q) => q.Select(t => new Row(
        t.Id, t.Title, t.AssignedUserId, t.Assignees.Where(a => a.IsResponsible).Select(a => a.UserId).ToList(), t.DueDate, t.Status,
        t.ActualCompletionDateUtc, t.ModifiedAtUtc, t.CreatedAtUtc, t.ReviewSubmittedAtUtc, t.ReviewStatus == NexusCore.Application.Approvals.ApprovalStatus.PendingApproval));

    public async Task<Result<TeamPerformanceDto>> GetPerformanceAsync(Guid tenantId, Guid userId, bool includeIndirect, int days, CancellationToken ct)
    {
        if (days is < 7 or > 365) return Result.Failure<TeamPerformanceDto>(Error.Validation("بازه باید بین ۷ تا ۳۶۵ روز باشد."));
        var now = DateTimeOffset.UtcNow;
        var today = IranDay(now);
        var from = today.AddDays(-days + 1);
        var below = await BelowAsync(tenantId, userId, includeIndirect, ct);
        if (below.Count == 0) return Result.Success(new TeamPerformanceDto(from, today, days, []));

        var ids = below.Select(s => s.UserId).ToList();
        var since = now.AddDays(-days);
        var rows = await Project(OfPeople(tenantId, ids)
            .Where(t => t.Status != TaskItemStatus.Completed || (t.ActualCompletionDateUtc != null && t.ActualCompletionDateUtc >= since)))
            .Take(Ceiling).ToListAsync(ct);

        // Returned-from-review counts come from the audit log of the tasks the people hold.
        var taskIds = rows.Select(r => r.Id.ToString()).ToList();
        var returns = taskIds.Count == 0 ? [] : await core.AuditLogs.AsNoTracking()
            .Where(a => a.TenantId == tenantId && a.EntityName == "TaskManagement.Task" && a.Action == ReturnedAction && a.OccurredAtUtc >= since && a.EntityId != null && taskIds.Contains(a.EntityId))
            .Select(a => a.EntityId!).ToListAsync(ct);
        var returnsByTask = returns.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());

        var set = ids.ToHashSet();
        var result = below.Select(person =>
        {
            var mine = rows.Where(r => r.People().Contains(person.UserId)).ToList();
            var done = mine.Where(r => r.Status == TaskItemStatus.Completed && r.Done is not null).Select(r => (Due: r.DueDate, Day: IranDay(r.Done!.Value))).ToList();
            var late = done.Where(d => d.Day > d.Due).ToList();
            var open = mine.Where(r => r.Status != TaskItemStatus.Completed).ToList();
            return new PerformanceRowDto(person.UserId, person.DisplayName, person.PositionTitle, person.Depth,
                done.Count, done.Count - late.Count, late.Count,
                late.Count == 0 ? null : Math.Round(late.Average(d => d.Day.DayNumber - d.Due.DayNumber), 1),
                done.Count == 0 ? null : Math.Round((double)(done.Count - late.Count) / done.Count, 3),
                mine.Sum(r => returnsByTask.GetValueOrDefault(r.Id.ToString())),
                open.Count, open.Count(r => r.DueDate < today));
        }).OrderByDescending(p => p.OverdueNow).ThenBy(p => p.OnTimeRate ?? 2).ToList();
        return Result.Success(new TeamPerformanceDto(from, today, days, result));
    }

    public async Task<Result<TeamAttentionDto>> GetAttentionAsync(Guid tenantId, Guid userId, bool includeIndirect, int overdueDays, int idleDays, int reviewDays, CancellationToken ct)
    {
        if (overdueDays is < 0 or > 365 || idleDays is < 1 or > 365 || reviewDays is < 1 or > 365)
            return Result.Failure<TeamAttentionDto>(Error.Validation("آستانه‌ها باید بین ۱ تا ۳۶۵ روز باشند (تأخیر می‌تواند ۰ باشد)."));
        var now = DateTimeOffset.UtcNow;
        var today = IranDay(now);
        var below = await BelowAsync(tenantId, userId, includeIndirect, ct);
        if (below.Count == 0) return Result.Success(new TeamAttentionDto(overdueDays, idleDays, reviewDays, []));

        var ids = below.Select(s => s.UserId).ToList();
        var names = below.ToDictionary(s => s.UserId, s => s.DisplayName);
        var open = await Project(OfPeople(tenantId, ids).Where(t => t.Status != TaskItemStatus.Completed)).Take(Ceiling).ToListAsync(ct);

        // Time logged lately counts as activity.
        var idleSince = now.AddDays(-idleDays);
        var openIds = open.Select(r => r.Id).ToList();
        var recentlyLogged = openIds.Count == 0 ? [] : (await db.TimeEntries.AsNoTracking()
            .Where(e => e.TenantId == tenantId && openIds.Contains(e.TaskId) && e.CreatedAtUtc >= idleSince)
            .Select(e => e.TaskId).Distinct().ToListAsync(ct)).ToHashSet();

        var items = new List<AttentionItemDto>();
        foreach (var r in open)
        {
            var person = r.People().FirstOrDefault(ids.Contains);
            var who = person == Guid.Empty ? (Guid?)null : person;
            AttentionItemDto Make(string reason, int d) => new(r.Id, r.Title, who, who is { } w ? names.GetValueOrDefault(w) : null, r.DueDate, reason, d, r.Status.ToString());

            var lateBy = today.DayNumber - r.DueDate.DayNumber;
            if (lateBy > 0 && lateBy >= overdueDays) items.Add(Make("overdue", lateBy));
            else if (lateBy <= 0 && lateBy >= -2 && r.Status == TaskItemStatus.Todo) items.Add(Make("unstarted", -lateBy));

            var touched = r.ModifiedAtUtc ?? r.CreatedAtUtc;
            if (touched < idleSince && !recentlyLogged.Contains(r.Id) && !r.InReview) items.Add(Make("idle", (int)(now - touched).TotalDays));
            if (r.InReview && r.ReviewSubmittedAtUtc is { } sent && now - sent >= TimeSpan.FromDays(reviewDays)) items.Add(Make("review", (int)(now - sent).TotalDays));
        }

        // The most urgent first: overdue by most days, then the rest by how long they have waited.
        var order = new Dictionary<string, int> { ["overdue"] = 0, ["review"] = 1, ["idle"] = 2, ["unstarted"] = 3 };
        return Result.Success(new TeamAttentionDto(overdueDays, idleDays, reviewDays,
            items.OrderBy(i => order[i.Reason]).ThenByDescending(i => i.Days).Take(500).ToList()));
    }
}
