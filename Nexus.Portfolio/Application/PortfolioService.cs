using Nexus.Actions.Application;
using Nexus.Actions.Domain;
using NexusCore.Application.Approvals;
using Nexus.Portfolio.Application.Dtos;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Application.Dtos;
using Nexus.ProjectManagement.Core.Domain;
using NexusCore.SharedKernel.Results;

namespace Nexus.Portfolio.Application;

/// <summary>
/// Owns nothing - reads Project from IProjectRepository and Action from IActionItemRepository,
/// the same repositories their own modules use, then applies the combined portfolio's
/// filtering and visibility rules. Grouping/expand-collapse are left to the client: the
/// fields needed to group (Status, Type/OrganizationUnitId, Manager/Responsible) are all
/// present in the result, and building a grouping tree server-side would just be presentation
/// logic duplicated from the UI.
/// </summary>
public sealed class PortfolioService(
    IProjectRepository projectRepository,
    IActionItemRepository actionRepository,
    IEnumerable<IVisibilityProvider>? visibilityProviders = null,
    IVisibilityRules? visibilityRules = null,
    IProjectMembershipReader? membershipReader = null,
    IProjectService? projectService = null,
    IPortfolioNames? names = null) : IPortfolioService
{
    public async Task<Result<PortfolioResultDto>> GetPortfolioAsync(PortfolioQuery query, CancellationToken cancellationToken)
    {
        var grant = await GetGrantAsync(query, cancellationToken);
        var rules = await GetRulesAsync(query, cancellationToken);

        var projectsPage = await projectRepository.ListAsync(
            new ListProjectsRequest(query.TenantId, PageNumber: 1, PageSize: 1000, Search: query.Search, OrganizationUnitId: query.OrganizationUnitId),
            cancellationToken);

        var actions = await actionRepository.ListAsync(query.TenantId, projectId: null, cancellationToken);

        var includeProjects = !EqualsIgnoreCase(query.Type, "Action") && query.Priority is null;
        var includeActions = query.Type is null || EqualsIgnoreCase(query.Type, "Action");

        var projects = !includeProjects ? [] : projectsPage.Items
            .Where(project => query.Type is null || EqualsIgnoreCase(query.Type, project.Type.ToString()))
            .Where(project => query.Status is null || project.Status.ToString() == query.Status)
            .Where(project => query.ApprovalStatus is null || project.ApprovalStatus.ToString() == query.ApprovalStatus)
            .Where(project => query.InvolvedUserId is null || project.OwnerUserId == query.InvolvedUserId || project.ManagerUserId == query.InvolvedUserId)
            .Where(project => IsVisible(project, query, grant, rules))
            .Select(project => new PortfolioProjectItem(
                project.Id, project.Name, project.Code, project.Type.ToString(), project.Status.ToString(),
                project.OrganizationUnitId, project.ManagerUserId, project.OwnerUserId, project.ApprovalStatus.ToString(),
                project.StartDate, project.EndDate))
            .ToList();

        var actionItems = !includeActions ? [] : actions
            .Where(action => string.IsNullOrWhiteSpace(query.Search) || action.Title.Contains(query.Search, StringComparison.OrdinalIgnoreCase))
            .Where(action => query.ApprovalStatus is null || action.ApprovalStatus.ToString() == query.ApprovalStatus)
            .Where(action => query.Priority is null || EqualsIgnoreCase(query.Priority, action.Priority.ToString()))
            .Where(action => query.InvolvedUserId is null || action.OwnerUserId == query.InvolvedUserId || action.ResponsibleUserId == query.InvolvedUserId)
            .Where(action => query.OrganizationUnitId is null || action.OrganizationUnitId == query.OrganizationUnitId)
            .Where(action => query.Status is null || action.Status.ToString() == query.Status)
            .Where(action => IsActionVisible(action, query, grant, rules))
            .Select(action => new PortfolioActionItem(
                action.Id, action.Title, action.Status.ToString(), action.OrganizationUnitId,
                action.ResponsibleUserId, action.OwnerUserId, action.ApprovalStatus.ToString(),
                action.StartDate, action.EndDate, action.Priority.ToString()))
            .ToList();

        return Result.Success(new PortfolioResultDto(projects, actionItems));
    }

    public async Task<Result<IReadOnlyList<ProjectDto>>> GetVisibleProjectsAsync(PortfolioQuery query, bool includeArchived, CancellationToken cancellationToken)
    {
        var grant = await GetGrantAsync(query, cancellationToken);
        var rules = await GetRulesAsync(query, cancellationToken);
        var page = await projectRepository.ListAsync(
            new ListProjectsRequest(query.TenantId, PageNumber: 1, PageSize: 1000, Search: query.Search, OrganizationUnitId: query.OrganizationUnitId),
            cancellationToken);

        var projects = page.Items
            .Where(project => includeArchived || project.Status != ProjectStatus.Archived)
            .Where(project => query.Type is null || EqualsIgnoreCase(query.Type, project.Type.ToString()))
            .Where(project => query.Status is null || project.Status.ToString() == query.Status)
            .Where(project => query.ApprovalStatus is null || project.ApprovalStatus.ToString() == query.ApprovalStatus)
            .Where(project => query.InvolvedUserId is null || project.OwnerUserId == query.InvolvedUserId || project.ManagerUserId == query.InvolvedUserId)
            .Where(project => IsVisible(project, query, grant, rules))
            .OrderByDescending(project => project.CreatedAtUtc)
            .Select(ToDto)
            .ToList();

        return Result.Success<IReadOnlyList<ProjectDto>>(projects);
    }

    public async Task<Result<PortfolioOverviewDto>> GetOverviewAsync(PortfolioQuery query, CancellationToken cancellationToken)
    {
        // What the user may see is decided by the database (the scope), and only the columns the list prints come back, not tracked:
        // the page used to cost every project's long texts and every action of the organization loaded and tracked, then filtered here.
        var (projectScope, actionScope) = await PortfolioVisibility.ScopesAsync(visibilityProviders, visibilityRules, query, cancellationToken);
        // One after the other, not together: each module has its own DbContext, so asking together takes a connection per module from
        // the pool for one request - under many users that is what exhausts it - for a few milliseconds of overlap.
        var rows = await projectRepository.ListOverviewAsync(projectScope, cancellationToken);
        var actionRows = await actionRepository.ListOverviewAsync(actionScope, cancellationToken);
        var teamProjects = membershipReader is null
            ? (IReadOnlySet<Guid>)new HashSet<Guid>()
            : await membershipReader.ListProjectIdsForUserAsync(query.TenantId, query.CurrentUserId, cancellationToken);

        // A project left "pending" while its approval was already decided is put right on read (all of them in one go), and the
        // list is then read again so it shows the repaired state. Nothing pending (the usual case) costs nothing extra.
        var pending = rows.Where(row => row.ApprovalStatus == ApprovalStatus.PendingApproval).Select(row => row.Id).ToList();
        if (projectService is not null && pending.Count > 0 && await projectService.SyncApprovalsAsync(pending, cancellationToken) > 0)
        {
            rows = await projectRepository.ListOverviewAsync(projectScope, cancellationToken);
        }

        var projects = rows
            .Select(row => new PortfolioOverviewProject(
                row.Id, row.Name, row.Code, row.Type, row.Status, row.ApprovalStatus,
                row.StartDate, row.EndDate, row.OrganizationUnitId, row.ManagerUserId, row.OwnerUserId,
                teamProjects.Contains(row.Id)))
            .ToList();

        var actions = actionRows
            .Select(row => new PortfolioOverviewAction(
                row.Id, row.Title, row.Status, row.StartDate, row.EndDate, row.OrganizationUnitId, row.ResponsibleUserId))
            .ToList();

        // The words the page prints for the unit and the person of each row, so it needs neither the unit tree nor the user list.
        if (names is not null)
        {
            var unitIds = projects.Select(p => p.OrganizationUnitId).Concat(actions.Select(a => (Guid?)a.OrganizationUnitId)).OfType<Guid>().Distinct().ToList();
            var userIds = projects.Select(p => p.ManagerUserId).Concat(actions.Select(a => a.ResponsibleUserId)).OfType<Guid>().Distinct().ToList();
            var unitPaths = await names.UnitPathsAsync(query.TenantId, unitIds, cancellationToken);
            var labels = await names.PersonLabelsAsync(userIds, cancellationToken);
            projects = projects.Select(p => p with
            {
                UnitPath = p.OrganizationUnitId is { } unit ? unitPaths.GetValueOrDefault(unit) : null,
                ManagerLabel = p.ManagerUserId is { } manager ? labels.GetValueOrDefault(manager) : null
            }).ToList();
            actions = actions.Select(a => a with
            {
                UnitPath = unitPaths.GetValueOrDefault(a.OrganizationUnitId),
                ResponsibleLabel = a.ResponsibleUserId is { } responsible ? labels.GetValueOrDefault(responsible) : null
            }).ToList();
        }

        return Result.Success(new PortfolioOverviewDto(projects, actions));
    }

    public async Task<Result<PortfolioCountsDto>> GetCountsAsync(PortfolioQuery query, DateOnly today, CancellationToken cancellationToken)
    {
        // Counted by the database: no project is loaded. A visible project still "pending" after its approval was decided is put right first.
        var (projectScope, _) = await PortfolioVisibility.ScopesAsync(visibilityProviders, visibilityRules, query, cancellationToken);
        if (projectService is not null)
        {
            var pending = await projectRepository.ListPendingIdsAsync(projectScope, cancellationToken);
            if (pending.Count > 0)
            {
                await projectService.SyncApprovalsAsync(pending, cancellationToken);
            }
        }

        return Result.Success(new PortfolioCountsDto(await projectRepository.CountOverdueAsync(projectScope, today, cancellationToken)));
    }

    // The visibility rule lives in PortfolioVisibility, shared with the dashboard.
    private Task<VisibilityGrant> GetGrantAsync(PortfolioQuery query, CancellationToken cancellationToken) =>
        PortfolioVisibility.GrantAsync(visibilityProviders, query, cancellationToken);

    private Task<VisibilityRules> GetRulesAsync(PortfolioQuery query, CancellationToken cancellationToken) =>
        PortfolioVisibility.RulesAsync(visibilityRules, query, cancellationToken);

    private static bool IsVisible(Project project, PortfolioQuery query, VisibilityGrant grant, VisibilityRules rules) =>
        query.ViewAll
        || (rules.ViewByOwner && project.OwnerUserId == query.CurrentUserId)
        || (rules.ViewByManagerOrResponsible && project.ManagerUserId == query.CurrentUserId)
        || grant.ProjectIds.Contains(project.Id)
        || (project.OrganizationUnitId is { } unit && grant.OrganizationUnitIds.Contains(unit));

    private static ProjectDto ToDto(Project project) => new(
        project.Id, project.TenantId, project.Name, project.Code, project.Type, project.Status, project.ApprovalStatus,
        project.OwnerUserId, project.ManagerUserId, project.OrganizationUnitId, project.WorkCalendarId,
        project.StartDate, project.EndDate, project.Cost,
        project.Goal, project.Requirements, project.Constraints, project.Assumptions, project.Description, project.Charter,
        project.CreatedAtUtc);

    private bool IsActionVisible(ActionItem action, PortfolioQuery query, VisibilityGrant grant, VisibilityRules rules) =>
        query.ViewAll
        || (rules.ViewByOwner && action.OwnerUserId == query.CurrentUserId)
        || (rules.ViewByManagerOrResponsible && action.ResponsibleUserId == query.CurrentUserId)
        || (visibilityRules is not null && rules.ViewByApprovers && action.ApproverUserIds.Contains(query.CurrentUserId)) // an action's own approvers see it once visibility rules are installed
        || grant.ActionIds.Contains(action.Id)
        || grant.OrganizationUnitIds.Contains(action.OrganizationUnitId)
        || (action.ProjectId is { } projectId && grant.ProjectIds.Contains(projectId));

    private static bool EqualsIgnoreCase(string? requested, string actual) =>
        string.Equals(requested, actual, StringComparison.OrdinalIgnoreCase);
}
