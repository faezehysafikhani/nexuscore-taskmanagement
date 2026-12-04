using Microsoft.EntityFrameworkCore;
using Nexus.OrgStructure.Application;
using Nexus.TaskManagement.Application;
using Nexus.TaskManagement.Domain;
using Nexus.TaskManagement.Infrastructure;
using NexusCore.SharedKernel.Results;

namespace Nexus.Integrations.TeamCapacity;

/// <summary>
/// The people below the caller in the organization structure (never the caller or anyone else), with the open work
/// each carries and the room left. Only counts and minutes leave this service - no task titles - so a manager sees how
/// full their people are without being shown tasks they could not open. Read-only.
///
/// Like the task reports, this reads with IgnoreQueryFilters (the task access filter would hide the subordinates'
/// tasks) and applies the tenant and the subordinate rule itself.
/// </summary>
public sealed class TeamCapacityService(TaskManagementDbContext db, IOrgStructureService orgStructure) : ITeamCapacityService
{
    private const int MaxWeeks = 12;
    private const int Ceiling = 20000;

    public async Task<Result<TeamCapacityDto>> GetAsync(Guid tenantId, Guid userId, TeamCapacityQuery query, CancellationToken cancellationToken)
    {
        if (query.Weeks is < 1 or > MaxWeeks)
        {
            return Result.Failure<TeamCapacityDto>(Error.Validation($"Choose between 1 and {MaxWeeks} weeks."));
        }

        var weekly = query.WeeklyCapacityMinutes ?? TimesheetService.DefaultWeeklyCapacityMinutes;
        if (weekly is < 0 or > 7 * 24 * 60)
        {
            return Result.Failure<TeamCapacityDto>(Error.Validation("The weekly capacity is not a possible number of minutes."));
        }

        var capacity = weekly * query.Weeks;

        // Someone with no place in the structure has nobody below them (the service may answer "not found").
        var below = ((await orgStructure.GetSubordinatesAsync(tenantId, userId, query.IncludeIndirect, cancellationToken)).Value ?? [])
            .Where(s => s.IsActive && s.UserId != userId)
            .GroupBy(s => s.UserId).Select(g => g.OrderBy(s => s.Depth).First())
            .ToList();
        if (below.Count == 0)
        {
            return Result.Success(new TeamCapacityDto(query.Weeks, weekly, []));
        }

        var ids = below.Select(s => s.UserId).ToList();
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(3.5)).DateTime);

        // A task that was split is finished by its parts; counting it too would count the work twice.
        var open = await db.Tasks.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.TenantId == tenantId && t.ArchivedAtUtc == null && t.SplitAtUtc == null && t.Status != TaskItemStatus.Completed)
            .Where(t => (t.AssignedUserId != null && ids.Contains(t.AssignedUserId.Value)) || t.Assignees.Any(a => a.IsResponsible && ids.Contains(a.UserId)))
            .Select(t => new
            {
                t.Id,
                t.AssignedUserId,
                Responsible = t.Assignees.Where(a => a.IsResponsible).Select(a => a.UserId).ToList(),
                t.DueDate,
                t.EstimatedMinutes,
            })
            .Take(Ceiling)
            .ToListAsync(cancellationToken);

        var estimatedIds = open.Where(t => t.EstimatedMinutes > 0).Select(t => t.Id).ToList();
        var logged = estimatedIds.Count == 0
            ? new Dictionary<Guid, int>()
            : await db.TimeEntries.AsNoTracking()
                .Where(e => e.TenantId == tenantId && estimatedIds.Contains(e.TaskId))
                .GroupBy(e => e.TaskId).Select(g => new { TaskId = g.Key, Minutes = g.Sum(e => e.Minutes) })
                .ToDictionaryAsync(x => x.TaskId, x => x.Minutes, cancellationToken);

        var tally = ids.ToDictionary(id => id, _ => new Tally());
        var inScope = ids.ToHashSet();
        foreach (var task in open)
        {
            var people = new HashSet<Guid>(task.Responsible);
            if (task.AssignedUserId is { } single)
            {
                people.Add(single);
            }

            // Everyone responsible shares the remaining time, those outside the team included.
            var sharing = Math.Max(1, people.Count);
            people.IntersectWith(inScope);
            if (people.Count == 0)
            {
                continue;
            }

            var remaining = task.EstimatedMinutes is > 0 ? Math.Max(0, task.EstimatedMinutes.Value - logged.GetValueOrDefault(task.Id)) : 0;
            foreach (var person in people)
            {
                var t = tally[person];
                t.Open++;
                if (task.DueDate < today)
                {
                    t.Overdue++;
                }

                if (task.EstimatedMinutes is not > 0)
                {
                    t.Unestimated++;
                }

                // Counted whole by each of them the time would be doubled, so it is shared.
                t.Remaining += (double)remaining / sharing;
            }
        }

        var rows = below.Select(s =>
        {
            var t = tally[s.UserId];
            var remaining = (int)Math.Round(t.Remaining);
            return new TeamCapacityRowDto(
                s.UserId, s.DisplayName, s.PositionTitle, s.Depth, t.Open, t.Overdue, t.Unestimated, remaining, capacity, capacity - remaining,
                capacity == 0 ? null : Math.Round((double)remaining / capacity, 2));
        }).OrderByDescending(r => r.FreeMinutes).ThenBy(r => r.Name, StringComparer.CurrentCulture).ToList();

        return Result.Success(new TeamCapacityDto(query.Weeks, weekly, rows));
    }

    private sealed class Tally
    {
        public int Open;
        public int Overdue;
        public int Unestimated;
        public double Remaining;
    }
}
