using Microsoft.EntityFrameworkCore;
using Nexus.TaskManagement.Application.Insights;
using Nexus.TaskManagement.Domain;
using NexusCore.Application.Approvals;
using NexusCore.Infrastructure.Persistence;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.TaskManagement.Infrastructure;

/// <summary>
/// Manager insights. Every query goes through the task context's own access filter, so the
/// answer covers exactly the tasks the caller may see (and never an archived one). Read-only.
/// </summary>
public sealed class TaskInsightsService(TaskManagementDbContext db, NexusCoreDbContext coreDb, ICurrentUserContext currentUser) : ITaskInsightsService
{
    private const int TrendWeeks = 8;
    private const int Window = 90;
    private const int Ceiling = 20000;

    // The same fixed Iran offset the module uses for "today" (DefaultDueDates).
    private static readonly TimeSpan IranOffset = TimeSpan.FromHours(3.5);

    private static DateOnly IranDay(DateTimeOffset moment) => DateOnly.FromDateTime(moment.ToOffset(IranOffset).DateTime);

    public async Task<Result<DependencyGraphDto>> GetDependencyGraphAsync(CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is not { } tenantId)
        {
            return Result.Failure<DependencyGraphDto>(Error.Unauthorized());
        }

        // Both ends must be tasks the caller may see: joining the (filtered) tasks drops the rest.
        var edges = await (from d in db.TaskDependencies.AsNoTracking()
                           join t in db.Tasks.AsNoTracking() on d.TaskId equals t.Id
                           join b in db.Tasks.AsNoTracking() on d.BlockedByTaskId equals b.Id
                           where d.TenantId == tenantId
                           select new DependencyEdgeDto(d.TaskId, d.BlockedByTaskId))
            .Take(Ceiling)
            .ToListAsync(cancellationToken);
        return Result.Success(new DependencyGraphDto(edges));
    }

    public async Task<Result<InsightsOverviewDto>> GetOverviewAsync(CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is not { } tenantId)
        {
            return Result.Failure<InsightsOverviewDto>(Error.Unauthorized());
        }

        var today = IranDay(DateTimeOffset.UtcNow);
        var now = DateTimeOffset.UtcNow;

        // A task that was split is finished by its parts; counting it too would count the work twice.
        var tasks = db.Tasks.AsNoTracking().Where(t => t.TenantId == tenantId && t.SplitAtUtc == null);
        var open = tasks.Where(t => t.Status != TaskItemStatus.Completed);

        var openCount = await open.CountAsync(cancellationToken);
        var overdue = await open.CountAsync(t => t.DueDate < today, cancellationToken);
        var inReview = await open.CountAsync(t => t.ReviewStatus == ApprovalStatus.PendingApproval, cancellationToken);
        var slaTracked = await tasks.CountAsync(t => t.SlaDueAtUtc != null, cancellationToken);
        var breachedSince = now.AddDays(-30);
        var slaBreached = await tasks.CountAsync(t => t.SlaBreachedAtUtc != null && t.SlaBreachedAtUtc >= breachedSince, cancellationToken);

        // Completed work of the last weeks: a task is on time when it was finished (Iran date) by its due date.
        var since = now.AddDays(-Window);
        var finished = await tasks
            .Where(t => t.Status == TaskItemStatus.Completed && t.ActualCompletionDateUtc != null && t.ActualCompletionDateUtc >= since)
            .Select(t => new { t.DueDate, Done = t.ActualCompletionDateUtc!.Value })
            .Take(Ceiling)
            .ToListAsync(cancellationToken);
        var rows = finished.Select(f => (Due: f.DueDate, Day: IranDay(f.Done))).ToList();

        var trend = new List<InsightsTrendPointDto>();
        for (var week = TrendWeeks - 1; week >= 0; week--)
        {
            var end = today.AddDays(-7 * week);
            var start = end.AddDays(-6);
            var inWeek = rows.Where(r => r.Day >= start && r.Day <= end).ToList();
            trend.Add(new InsightsTrendPointDto(start, inWeek.Count, inWeek.Count(r => r.Day <= r.Due)));
        }

        // Who carries the most overdue work: the people responsible for the late tasks.
        var late = await open.Where(t => t.DueDate < today)
            .Select(t => new { t.AssignedUserId, Responsible = t.Assignees.Where(a => a.IsResponsible).Select(a => a.UserId).ToList() })
            .Take(Ceiling)
            .ToListAsync(cancellationToken);
        var overdueBy = new Dictionary<Guid, int>();
        foreach (var task in late)
        {
            var people = new HashSet<Guid>(task.Responsible);
            if (task.AssignedUserId is { } single)
            {
                people.Add(single);
            }

            foreach (var id in people)
            {
                overdueBy[id] = overdueBy.GetValueOrDefault(id) + 1;
            }
        }

        var top = overdueBy.OrderByDescending(p => p.Value).ThenBy(p => p.Key).Take(6).ToList();
        var topIds = top.Select(p => p.Key).ToList();
        var names = topIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await coreDb.Users.Where(u => topIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        var openByPerson = new Dictionary<Guid, int>();
        if (topIds.Count > 0)
        {
            var mine = await open
                .Where(t => (t.AssignedUserId != null && topIds.Contains(t.AssignedUserId.Value)) || t.Assignees.Any(a => a.IsResponsible && topIds.Contains(a.UserId)))
                .Select(t => new { t.AssignedUserId, Responsible = t.Assignees.Where(a => a.IsResponsible).Select(a => a.UserId).ToList() })
                .Take(Ceiling)
                .ToListAsync(cancellationToken);
            foreach (var task in mine)
            {
                var people = new HashSet<Guid>(task.Responsible);
                if (task.AssignedUserId is { } single)
                {
                    people.Add(single);
                }

                foreach (var id in people.Where(topIds.Contains))
                {
                    openByPerson[id] = openByPerson.GetValueOrDefault(id) + 1;
                }
            }
        }

        var mostOverdue = top
            .Select(p => new InsightsPersonLoadDto(p.Key, names.GetValueOrDefault(p.Key) ?? string.Empty, openByPerson.GetValueOrDefault(p.Key), p.Value))
            .ToList();

        return Result.Success(new InsightsOverviewDto(
            today, openCount, overdue, inReview, rows.Count, rows.Count(r => r.Day <= r.Due), slaTracked, slaBreached, trend, mostOverdue));
    }
}

/// <summary>Who changed what on the tasks, read from the shared audit log.</summary>
public sealed class TaskAuditFeed(TaskManagementDbContext db, NexusCoreDbContext coreDb, ICurrentUserContext currentUser) : ITaskAuditFeed
{
    public async Task<Result<PagedResult<AuditFeedEntryDto>>> ListAsync(AuditFeedQuery query, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is not { } tenantId)
        {
            return Result.Failure<PagedResult<AuditFeedEntryDto>>(Error.Unauthorized());
        }

        var logs = coreDb.AuditLogs.AsNoTracking().Where(a => a.TenantId == tenantId);
        if (!query.AllEntities)
        {
            logs = logs.Where(a => a.EntityName == TaskActivityService.TaskEntityName);
        }

        if (query.UserId is { } userId)
        {
            logs = logs.Where(a => a.UserId == userId);
        }

        if (query.FromUtc is { } from)
        {
            logs = logs.Where(a => a.OccurredAtUtc >= from);
        }

        if (query.ToUtc is { } to)
        {
            logs = logs.Where(a => a.OccurredAtUtc <= to);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var text = query.Search.Trim();
            logs = logs.Where(a => a.Action.Contains(text) || (a.Details != null && a.Details.Contains(text)));
        }

        var total = await logs.CountAsync(cancellationToken);
        var ordered = query.NewestFirst ? logs.OrderByDescending(a => a.OccurredAtUtc) : logs.OrderBy(a => a.OccurredAtUtc);
        var page = await ordered.Skip((query.PageNumber - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);

        var userIds = page.Where(a => a.UserId.HasValue).Select(a => a.UserId!.Value).Distinct().ToList();
        var names = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await coreDb.Users.Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);

        // Titles only for tasks the caller may see (the task context's access filter); the rest show no title.
        var taskIds = page
            .Where(a => a.EntityName == TaskActivityService.TaskEntityName && Guid.TryParse(a.EntityId, out _))
            .Select(a => Guid.Parse(a.EntityId!))
            .Distinct()
            .ToList();
        var titles = taskIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Tasks.AsNoTracking().IgnoreQueryFilters().Where(t => t.TenantId == tenantId && taskIds.Contains(t.Id)).Select(t => new { t.Id, t.Title }).ToDictionaryAsync(t => t.Id, t => t.Title, cancellationToken);
        var visible = taskIds.Count == 0
            ? new HashSet<Guid>()
            : (await db.Tasks.AsNoTracking().Where(t => t.TenantId == tenantId && taskIds.Contains(t.Id)).Select(t => t.Id).ToListAsync(cancellationToken)).ToHashSet();

        var items = page.Select(a =>
        {
            string? title = null;
            if (a.EntityName == TaskActivityService.TaskEntityName && Guid.TryParse(a.EntityId, out var id) && visible.Contains(id))
            {
                title = titles.GetValueOrDefault(id);
            }

            return new AuditFeedEntryDto(
                a.Id, a.OccurredAtUtc, a.UserId,
                a.UserId is { } uid ? names.GetValueOrDefault(uid) : null,
                a.Action, a.EntityName, a.EntityId, title, a.Details, a.IpAddress);
        }).ToList();

        return Result.Success(new PagedResult<AuditFeedEntryDto>(items, query.PageNumber, query.PageSize, total));
    }
}
