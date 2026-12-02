using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Application.Dtos;
using Nexus.ProjectManagement.Core.Domain;
using NexusCore.Application.Approvals;
using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.Core.Infrastructure;

public sealed class ProjectRepository(ProjectManagementCoreDbContext dbContext, NexusCore.SharedKernel.Interfaces.ICurrentUserContext? currentUser = null) : IProjectRepository
{
    public Task<Project?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        // M7: by id, only within the signed-in user's organization (no user, e.g. a background job: unrestricted).
        var tenant = currentUser?.TenantId;
        return dbContext.Projects.SingleOrDefaultAsync(project => project.Id == id && (tenant == null || project.TenantId == tenant), cancellationToken);
    }

    public async Task<IReadOnlyList<Project>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var tenant = currentUser?.TenantId;
        var wanted = ids.ToArray();
        return await dbContext.Projects.Where(project => wanted.Contains(project.Id) && (tenant == null || project.TenantId == tenant)).ToListAsync(cancellationToken);
    }

    public async Task<PagedResult<Project>> ListAsync(ListProjectsRequest request, CancellationToken cancellationToken)
    {
        var query = dbContext.Projects.Where(project => project.TenantId == request.TenantId);

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            query = query.Where(project =>
                project.Name.Contains(request.Search) || project.Code.Contains(request.Search));
        }

        if (request.WorkCalendarId is { } calendarId)
        {
            query = query.Where(project => project.WorkCalendarId == calendarId);
        }

        if (request.Type is { } type)
        {
            query = query.Where(project => project.Type == type);
        }

        if (request.Status is { } status)
        {
            query = query.Where(project => project.Status == status);
        }

        if (request.OrganizationUnitId is { } organizationUnitId)
        {
            query = query.Where(project => project.OrganizationUnitId == organizationUnitId);
        }

        if (request.ManagerUserId is { } managerUserId)
        {
            query = query.Where(project => project.ManagerUserId == managerUserId);
        }

        var total = await query.CountAsync(cancellationToken);

        query = ApplySort(query, request.SortBy, request.SortDescending);

        var pageNumber = Math.Max(1, request.PageNumber);
        var pageSize = Math.Clamp(request.PageSize, 1, 1000);
        var items = await query
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<Project>(items, pageNumber, pageSize, total);
    }

    public Task<bool> CodeExistsAsync(Guid tenantId, string code, Guid? excludeId, CancellationToken cancellationToken) =>
        dbContext.Projects.AnyAsync(
            project => project.TenantId == tenantId && project.Code == code && project.Id != excludeId,
            cancellationToken);

    // The portfolio's visibility rule as a database filter (projects the user may see, archived ones left out).
    private IQueryable<Project> Visible(ProjectVisibilityScope scope)
    {
        var projectIds = scope.ProjectIds.ToArray();
        var unitIds = scope.OrganizationUnitIds.ToArray();
        var user = scope.UserId;
        return dbContext.Projects.AsNoTracking()
            .Where(project => project.TenantId == scope.TenantId && project.Status != ProjectStatus.Archived)
            .Where(project => scope.All
                || (scope.ByOwner && project.OwnerUserId == user)
                || (scope.ByManager && project.ManagerUserId == user)
                || projectIds.Contains(project.Id)
                || (project.OrganizationUnitId != null && unitIds.Contains(project.OrganizationUnitId.Value)));
    }

    public async Task<IReadOnlyList<ProjectStatusCount>> CountByStatusAsync(ProjectVisibilityScope scope, CancellationToken cancellationToken) =>
        await Visible(scope)
            .GroupBy(project => new { project.Status, project.ApprovalStatus })
            .Select(group => new ProjectStatusCount(group.Key.Status, group.Key.ApprovalStatus, group.Count()))
            .ToListAsync(cancellationToken);

    public async Task<ProjectsOnDay> ListRunningOnAsync(ProjectVisibilityScope scope, DateOnly day, int take, CancellationToken cancellationToken)
    {
        var running = Visible(scope).Where(project => (project.StartDate != null || project.EndDate != null)
            && (project.StartDate == null || project.StartDate <= day)
            && (project.EndDate == null || project.EndDate >= day));
        Expression<Func<Project, ProjectOnDay>> row = project =>
            new ProjectOnDay(project.Id, project.Name, project.Status, project.ApprovalStatus, project.StartDate, project.EndDate, project.CreatedAtUtc);

        // The usual day has far fewer than `take` projects: one filtered, projected query, put in order here. Only a day with more than
        // `take` is counted and cut by the database (the newest `take` of them).
        var rows = await running.Select(row).Take(take + 1).ToListAsync(cancellationToken);
        if (rows.Count <= take)
        {
            return new ProjectsOnDay(rows.OrderByDescending(item => item.CreatedAtUtc).ToList(), rows.Count);
        }

        var total = await running.CountAsync(cancellationToken);
        var newest = await running.OrderByDescending(project => project.CreatedAtUtc).Select(row).Take(take).ToListAsync(cancellationToken);
        return new ProjectsOnDay(newest, total);
    }

    public async Task<IReadOnlyList<ProjectOverviewRow>> ListOverviewAsync(ProjectVisibilityScope scope, CancellationToken cancellationToken) =>
        // Put in order here: a plain in-memory sort of the lines is cheap, and it keeps the statement free of an ORDER BY on a
        // DateTimeOffset (which not every database can do).
        (await Visible(scope)
            .Select(project => new ProjectOverviewRow(
                project.Id, project.Name, project.Code, project.Type, project.Status, project.ApprovalStatus,
                project.StartDate, project.EndDate, project.OrganizationUnitId, project.ManagerUserId, project.OwnerUserId, project.CreatedAtUtc))
            .ToListAsync(cancellationToken))
        .OrderByDescending(row => row.CreatedAtUtc).ToList();

    public Task<int> CountOverdueAsync(ProjectVisibilityScope scope, DateOnly today, CancellationToken cancellationToken) =>
        Visible(scope).CountAsync(project => project.ApprovalStatus == ApprovalStatus.Approved
            && project.Status != ProjectStatus.Completed && project.Status != ProjectStatus.Archived
            && project.EndDate < today, cancellationToken);

    public async Task<IReadOnlySet<Guid>> ListApprovedIdsAsync(Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken)
    {
        var wanted = projectIds.ToArray();
        return (await dbContext.Projects.AsNoTracking()
            .Where(project => project.TenantId == tenantId && project.ApprovalStatus == ApprovalStatus.Approved && wanted.Contains(project.Id))
            .Select(project => project.Id)
            .ToListAsync(cancellationToken)).ToHashSet();
    }

    public async Task<IReadOnlyList<Guid>> ListPendingIdsAsync(ProjectVisibilityScope scope, CancellationToken cancellationToken) =>
        await Visible(scope)
            .Where(project => project.ApprovalStatus == ApprovalStatus.PendingApproval)
            .Select(project => project.Id)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(Project project, CancellationToken cancellationToken)
    {
        await dbContext.Projects.AddAsync(project, cancellationToken);
    }

    public Task<bool> NameExistsAsync(Guid tenantId, string name, Guid? excludeId, CancellationToken cancellationToken)
    {
        var wanted = name.Trim().ToLower();
        return dbContext.Projects.AnyAsync(
            project => project.TenantId == tenantId && project.Name.ToLower() == wanted && project.Id != excludeId,
            cancellationToken);
    }

    public async Task<string?> NextCodeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var codes = await dbContext.Projects
            .Where(project => project.TenantId == tenantId && project.Code.StartsWith("P"))
            .Select(project => project.Code)
            .ToListAsync(cancellationToken);

        var highest = codes
            .Select(code => int.TryParse(code.AsSpan(1), out var number) ? number : 0)
            .DefaultIfEmpty(0)
            .Max();
        return $"P{highest + 1:D4}";
    }

    public Task RemoveAsync(Project project, CancellationToken cancellationToken)
    {
        dbContext.Projects.Remove(project);
        return Task.CompletedTask;
    }

    private static IQueryable<Project> ApplySort(IQueryable<Project> query, ProjectSortBy sortBy, bool descending) => sortBy switch
    {
        ProjectSortBy.Name => descending ? query.OrderByDescending(p => p.Name) : query.OrderBy(p => p.Name),
        ProjectSortBy.Code => descending ? query.OrderByDescending(p => p.Code) : query.OrderBy(p => p.Code),
        ProjectSortBy.StartDate => descending ? query.OrderByDescending(p => p.StartDate) : query.OrderBy(p => p.StartDate),
        ProjectSortBy.EndDate => descending ? query.OrderByDescending(p => p.EndDate) : query.OrderBy(p => p.EndDate),
        ProjectSortBy.Status => descending ? query.OrderByDescending(p => p.Status) : query.OrderBy(p => p.Status),
        _ => descending ? query.OrderByDescending(p => p.CreatedAtUtc) : query.OrderBy(p => p.CreatedAtUtc)
    };
}
