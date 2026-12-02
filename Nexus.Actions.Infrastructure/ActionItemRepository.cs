using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Nexus.Actions.Application;
using Nexus.Actions.Domain;

namespace Nexus.Actions.Infrastructure;

public sealed class ActionItemRepository(ActionsDbContext dbContext, NexusCore.SharedKernel.Interfaces.ICurrentUserContext? currentUser = null) : IActionItemRepository
{
    public Task<ActionItem?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        // M7: by id, only within the signed-in user's organization (no user, e.g. a background job: unrestricted).
        var tenant = currentUser?.TenantId;
        return dbContext.Actions.SingleOrDefaultAsync(action => action.Id == id && (tenant == null || action.TenantId == tenant), cancellationToken);
    }

    public async Task<IReadOnlyList<ActionItem>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken)
    {
        var query = dbContext.Actions.Where(action => action.TenantId == tenantId);

        if (projectId is { } id)
        {
            query = query.Where(action => action.ProjectId == id);
        }

        return await query.OrderByDescending(action => action.CreatedAtUtc).ToListAsync(cancellationToken);
    }

    // The portfolio's visibility rule as a database filter (actions the user may see).
    private IQueryable<ActionItem> Visible(ActionVisibilityScope scope)
    {
        var actionIds = scope.ActionIds.ToArray();
        var unitIds = scope.OrganizationUnitIds.ToArray();
        var projectIds = scope.ProjectIds.ToArray();
        var user = scope.UserId;
        return dbContext.Actions.AsNoTracking()
            .Where(action => action.TenantId == scope.TenantId)
            .Where(action => scope.All
                || (scope.ByOwner && action.OwnerUserId == user)
                || (scope.ByResponsible && action.ResponsibleUserId == user)
                || (scope.ByApprovers && (action.Approver1UserId == user || action.Approver2UserId == user || action.Approver3UserId == user))
                || actionIds.Contains(action.Id)
                || unitIds.Contains(action.OrganizationUnitId)
                || (action.ProjectId != null && projectIds.Contains(action.ProjectId.Value)));
    }

    public async Task<IReadOnlyList<ActionStatusCount>> CountByStatusAsync(ActionVisibilityScope scope, CancellationToken cancellationToken) =>
        await Visible(scope)
            .GroupBy(action => action.Status)
            .Select(group => new ActionStatusCount(group.Key, group.Count()))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ActionOverviewRow>> ListOverviewAsync(ActionVisibilityScope scope, CancellationToken cancellationToken) =>
        (await Visible(scope)
            .Select(action => new ActionOverviewRow(
                action.Id, action.Title, action.Status, action.StartDate, action.EndDate, action.OrganizationUnitId, action.ResponsibleUserId, action.CreatedAtUtc))
            .ToListAsync(cancellationToken))
        .OrderByDescending(row => row.CreatedAtUtc).ToList();

    public async Task<IReadOnlyList<Guid>> ListDueIdsForResponsibleAsync(Guid tenantId, Guid userId, DateOnly today, CancellationToken cancellationToken) =>
        await dbContext.Actions.AsNoTracking()
            .Where(action => action.TenantId == tenantId && action.ResponsibleUserId == userId
                && (action.Status == ActionStatus.Open || (action.EndDate < today && action.Status != ActionStatus.Completed)))
            .Select(action => action.Id)
            .ToListAsync(cancellationToken);

    public async Task<ActionsOnDay> ListRunningOnAsync(ActionVisibilityScope scope, DateOnly day, int take, CancellationToken cancellationToken)
    {
        var running = Visible(scope).Where(action => (action.StartDate != null || action.EndDate != null)
            && (action.StartDate == null || action.StartDate <= day)
            && (action.EndDate == null || action.EndDate >= day));
        Expression<Func<ActionItem, ActionOnDay>> row = action =>
            new ActionOnDay(action.Id, action.Title, action.Status, action.StartDate, action.EndDate, action.CreatedAtUtc);

        // The usual day has far fewer than `take` actions: one filtered, projected query, put in order here. Only a day with more than
        // `take` is counted and cut by the database (the newest `take` of them).
        var rows = await running.Select(row).Take(take + 1).ToListAsync(cancellationToken);
        if (rows.Count <= take)
        {
            return new ActionsOnDay(rows.OrderByDescending(item => item.CreatedAtUtc).ToList(), rows.Count);
        }

        var total = await running.CountAsync(cancellationToken);
        var newest = await running.OrderByDescending(action => action.CreatedAtUtc).Select(row).Take(take).ToListAsync(cancellationToken);
        return new ActionsOnDay(newest, total);
    }

    public async Task AddAsync(ActionItem action, CancellationToken cancellationToken)
    {
        await dbContext.Actions.AddAsync(action, cancellationToken);
    }

    public Task RemoveAsync(ActionItem action, CancellationToken cancellationToken)
    {
        dbContext.Actions.Remove(action);
        return Task.CompletedTask;
    }
}
