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
    IProjectService? projectService = null) : IPortfolioService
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
        var grant = await GetGrantAsync(query, cancellationToken);
        var rules = await GetRulesAsync(query, cancellationToken);
        var page = await projectRepository.ListAsync(
            new ListProjectsRequest(query.TenantId, PageNumber: 1, PageSize: 1000), cancellationToken);
        var teamProjects = membershipReader is null
            ? (IReadOnlySet<Guid>)new HashSet<Guid>()
            : await membershipReader.ListProjectIdsForUserAsync(query.TenantId, query.CurrentUserId, cancellationToken);

        var visible = page.Items
            .Where(project => project.Status != ProjectStatus.Archived)
            .Where(project => IsVisible(project, query, grant, rules))
            .OrderByDescending(project => project.CreatedAtUtc)
            .ToList();
        var repaired = await RepairStalePendingAsync(visible, cancellationToken);

        var projects = visible
            .Select(project =>
            {
                var (approval, status) = repaired.TryGetValue(project.Id, out var fixedState) ? fixedState : (project.ApprovalStatus, project.Status);
                return new PortfolioOverviewProject(
                    project.Id, project.Name, project.Code, project.Type, status, approval,
                    project.StartDate, project.EndDate, project.OrganizationUnitId, project.ManagerUserId, project.OwnerUserId,
                    teamProjects.Contains(project.Id));
            })
            .ToList();

        var actions = (await actionRepository.ListAsync(query.TenantId, projectId: null, cancellationToken))
            .Where(action => IsActionVisible(action, query, grant, rules))
            .Select(action => new PortfolioOverviewAction(
                action.Id, action.Title, action.Status, action.StartDate, action.EndDate, action.OrganizationUnitId, action.ResponsibleUserId))
            .ToList();

        return Result.Success(new PortfolioOverviewDto(projects, actions));
    }

    public async Task<Result<PortfolioCountsDto>> GetCountsAsync(PortfolioQuery query, DateOnly today, CancellationToken cancellationToken)
    {
        var grant = await GetGrantAsync(query, cancellationToken);
        var rules = await GetRulesAsync(query, cancellationToken);
        var page = await projectRepository.ListAsync(
            new ListProjectsRequest(query.TenantId, PageNumber: 1, PageSize: 1000), cancellationToken);

        var visible = page.Items.Where(project => IsVisible(project, query, grant, rules)).ToList();
        var repaired = await RepairStalePendingAsync(visible, cancellationToken);

        var overdue = visible.Count(project =>
        {
            var (approval, status) = repaired.TryGetValue(project.Id, out var fixedState) ? fixedState : (project.ApprovalStatus, project.Status);
            return approval == ApprovalStatus.Approved
                && status is not (ProjectStatus.Completed or ProjectStatus.Archived)
                && project.EndDate < today;
        });

        return Result.Success(new PortfolioCountsDto(overdue));
    }

    // A project left "pending" while its approval was already decided (or withdrawn) is put right on read, the same repair a single
    // project gets when it is read (IProjectService.SyncApprovalAsync). Only the visible projects still pending are looked at, so a
    // list with nothing pending costs nothing extra. Returns the repaired states by project id.
    private async Task<Dictionary<Guid, (ApprovalStatus Approval, ProjectStatus Status)>> RepairStalePendingAsync(
        IEnumerable<Project> projects, CancellationToken cancellationToken)
    {
        var repaired = new Dictionary<Guid, (ApprovalStatus, ProjectStatus)>();
        if (projectService is null)
        {
            return repaired;
        }

        foreach (var project in projects.Where(p => p.ApprovalStatus == ApprovalStatus.PendingApproval))
        {
            var synced = await projectService.SyncApprovalAsync(project.Id, cancellationToken);
            if (synced.IsSuccess && (synced.Value!.ApprovalStatus != project.ApprovalStatus || synced.Value.Status != project.Status))
            {
                repaired[project.Id] = (synced.Value.ApprovalStatus, synced.Value.Status);
            }
        }

        return repaired;
    }

    // Besides what a user owns, manages or is responsible for, any installed visibility providers
    // (team membership, organisation chart, pending approvals...) can show them more. Skipped for
    // ViewAll, which already sees everything.
    private async Task<VisibilityGrant> GetGrantAsync(PortfolioQuery query, CancellationToken cancellationToken)
    {
        if (query.ViewAll || visibilityProviders is null)
        {
            return VisibilityGrant.None;
        }

        var grants = new List<VisibilityGrant>();
        foreach (var provider in visibilityProviders)
        {
            grants.Add(await provider.GetGrantAsync(query.TenantId, query.CurrentUserId, cancellationToken));
        }

        return VisibilityGrant.Union(grants);
    }

    // Which ways of seeing other people's work are switched on; all of them when nothing says otherwise.
    private async Task<VisibilityRules> GetRulesAsync(PortfolioQuery query, CancellationToken cancellationToken) =>
        query.ViewAll || visibilityRules is null ? VisibilityRules.AllOn : await visibilityRules.GetAsync(query.TenantId, cancellationToken);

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
