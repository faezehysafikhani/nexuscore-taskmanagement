using Nexus.Actions.Application;
using Nexus.Actions.Domain;
using Nexus.Portfolio.Application.Dtos;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Domain;
using NexusCore.Application.Approvals;
using NexusCore.SharedKernel.Results;

namespace Nexus.Portfolio.Application;

/// <summary>
/// Reads the dashboard's numbers straight from the database: group-by counts for the cards and the chart, and a projected, date-filtered
/// list for the day panel. The rules are the ones the page applied to the full project list before: a project is "active" when it is
/// approved and in progress or on hold; an action is "open" unless it is completed; a project or action belongs to a day while the day lies
/// between its start and end dates (a missing end or start leaves that side open).
/// </summary>
public sealed class PortfolioDashboardService(
    IProjectRepository projectRepository,
    IActionItemRepository actionRepository,
    IEnumerable<IVisibilityProvider>? visibilityProviders = null,
    IVisibilityRules? visibilityRules = null,
    IProjectService? projectService = null) : IPortfolioDashboardService
{
    public async Task<Result<DashboardSummaryDto>> GetSummaryAsync(PortfolioQuery query, CancellationToken cancellationToken)
    {
        var (projectScope, actionScope) = await ScopesAsync(query, cancellationToken);
        // One after the other, not together: each module has its own DbContext, so asking together takes a second connection from the
        // pool for the same request. Under many users that is what runs the pool dry; these are small, indexed queries, so the
        // few milliseconds saved by overlapping them are not worth it.
        var projects = await ProjectCountsAsync(projectScope, cancellationToken);
        var actions = await actionRepository.CountByStatusAsync(actionScope, cancellationToken);
        return Result.Success(SummaryOf(projects, actions));
    }

    public async Task<Result<DashboardOverviewDto>> GetOverviewAsync(PortfolioQuery query, CancellationToken cancellationToken)
    {
        // The projects are counted by status ONCE and both the cards and the chart are made from that count (asked separately,
        // each of them used to count them again, with a whole request - session check included - of its own).
        var (projectScope, actionScope) = await ScopesAsync(query, cancellationToken);
        var projects = await ProjectCountsAsync(projectScope, cancellationToken);
        var actions = await actionRepository.CountByStatusAsync(actionScope, cancellationToken);
        return Result.Success(new DashboardOverviewDto(SummaryOf(projects, actions), ChartsOf(projects)));
    }

    private static DashboardSummaryDto SummaryOf(IReadOnlyList<ProjectStatusCount> projects, IReadOnlyList<ActionStatusCount> actions)
    {
        var total = projects.Sum(row => row.Count);
        var active = projects.Where(IsActive).Sum(row => row.Count);
        var percentage = total == 0 ? 0 : (int)Math.Round(active * 100d / total, MidpointRounding.AwayFromZero);

        return new DashboardSummaryDto(
            total, actions.Sum(row => row.Count), active, percentage,
            actions.Where(row => row.Status != ActionStatus.Completed).Sum(row => row.Count));
    }

    // The chart's own categories (the same numbers it showed before): "in progress" is the active projects.
    private static DashboardChartsDto ChartsOf(IReadOnlyList<ProjectStatusCount> projects)
    {
        int Count(Func<ProjectStatusCount, bool> match) => projects.Where(match).Sum(row => row.Count);
        return new DashboardChartsDto(
        [
            new("InProgress", Count(IsActive)),
            new("Planning", Count(row => row.Status == ProjectStatus.Draft)),
            new("Completed", Count(row => row.Status == ProjectStatus.Completed)),
            new("OnHold", Count(row => row.Status == ProjectStatus.OnHold))
        ]);
    }

    public async Task<Result<DashboardChartsDto>> GetChartsAsync(PortfolioQuery query, CancellationToken cancellationToken)
    {
        var (projectScope, _) = await ScopesAsync(query, cancellationToken);
        return Result.Success(ChartsOf(await ProjectCountsAsync(projectScope, cancellationToken)));
    }

    /// <summary>
    /// The most items of each kind the day panel gets. A day with more shows the newest of them and says how many there are in all
    /// (the counts in the answer are always the true ones), so a day with thousands of projects does not send or draw thousands of rows.
    /// </summary>
    public const int DailyAgendaLimit = 200;

    public async Task<Result<DashboardDailyAgendaDto>> GetDailyAgendaAsync(PortfolioQuery query, DateOnly day, CancellationToken cancellationToken)
    {
        var (projectScope, actionScope) = await ScopesAsync(query, cancellationToken);
        // One after the other (one pooled connection at a time per request): see GetSummaryAsync.
        var projectsOnDay = await projectRepository.ListRunningOnAsync(projectScope, day, DailyAgendaLimit, cancellationToken);
        var actionsOnDay = await actionRepository.ListRunningOnAsync(actionScope, day, DailyAgendaLimit, cancellationToken);

        // A project left "pending" after its approval was decided is shown as it really is (same repair as the project lists, checked
        // for all the pending ones shown together).
        var pending = projectsOnDay.Items.Where(row => row.ApprovalStatus == ApprovalStatus.PendingApproval).Select(row => row.Id).ToList();
        if (pending.Count > 0 && projectService is not null && await projectService.SyncApprovalsAsync(pending, cancellationToken) > 0)
        {
            projectsOnDay = await projectRepository.ListRunningOnAsync(projectScope, day, DailyAgendaLimit, cancellationToken);
        }

        var projects = projectsOnDay.Items.Select(row => new DashboardAgendaProjectDto(row.Id, row.Name, row.Status, row.StartDate, row.EndDate)).ToList();
        var actions = actionsOnDay.Items
            .Select(row => new DashboardAgendaActionDto(row.Id, row.Title, row.Status, row.StartDate, row.EndDate))
            .ToList();

        return Result.Success(new DashboardDailyAgendaDto(day, projectsOnDay.Total, actionsOnDay.Total, projects, actions));
    }

    private static bool IsActive(ProjectStatusCount row) =>
        row.ApprovalStatus == ApprovalStatus.Approved && row.Status is ProjectStatus.Active or ProjectStatus.OnHold;

    /// <summary>
    /// The counts by status; if some visible projects are still "pending", their approvals are checked first (a decided approval whose
    /// follow-up failed leaves the project pending for ever - the repair the project lists do) and the counts are then read again.
    /// </summary>
    private async Task<IReadOnlyList<ProjectStatusCount>> ProjectCountsAsync(ProjectVisibilityScope scope, CancellationToken cancellationToken)
    {
        var counts = await projectRepository.CountByStatusAsync(scope, cancellationToken);
        if (projectService is null || !counts.Any(row => row.ApprovalStatus == ApprovalStatus.PendingApproval && row.Count > 0))
        {
            return counts;
        }

        var pending = await projectRepository.ListPendingIdsAsync(scope, cancellationToken);
        return await projectService.SyncApprovalsAsync(pending, cancellationToken) > 0
            ? await projectRepository.CountByStatusAsync(scope, cancellationToken)
            : counts;
    }

    private Task<(ProjectVisibilityScope Projects, ActionVisibilityScope Actions)> ScopesAsync(PortfolioQuery query, CancellationToken cancellationToken) =>
        PortfolioVisibility.ScopesAsync(visibilityProviders, visibilityRules, query, cancellationToken);
}
