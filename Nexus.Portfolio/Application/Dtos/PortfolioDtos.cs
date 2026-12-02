namespace Nexus.Portfolio.Application.Dtos;

public sealed record PortfolioProjectItem(
    Guid Id, string Name, string Code, string Type, string Status,
    Guid? OrganizationUnitId, Guid? ManagerUserId, Guid? OwnerUserId, string ApprovalStatus,
    DateOnly? StartDate = null, DateOnly? EndDate = null);

public sealed record PortfolioActionItem(
    Guid Id, string Title, string Status, Guid OrganizationUnitId,
    Guid? ResponsibleUserId, Guid? OwnerUserId, string ApprovalStatus,
    DateOnly? StartDate = null, DateOnly? EndDate = null, string? Priority = null);

public sealed record PortfolioResultDto(IReadOnlyList<PortfolioProjectItem> Projects, IReadOnlyList<PortfolioActionItem> Actions);

/// <summary>
/// ViewAll must only ever be set true by a caller that has already been authorized for
/// Portfolio.ViewAll at the endpoint - see PortfolioEndpoints. When false, results are always
/// filtered server-side to items CurrentUserId owns, manages, or is responsible for (real
/// backend filtering, not a UI hint) - rule: "صرف Hide کردن UI کافی نیست".
///
/// The optional trailing filters (all null = no narrowing) are applied on top of - never instead
/// of - that visibility rule. Search matches a project's name or code and an action's title.
/// InvolvedUserId matches a project's owner or manager and an action's owner or responsible.
/// Type is "Waterfall" or "Agile" (projects only; actions are then left out) or "Action"
/// (actions only; projects are then left out). Status and ApprovalStatus are matched against
/// the enum names, like Status already was. Priority is an action-only attribute
/// ("Low", "Normal", "High" or "Urgent"), so setting it leaves projects out.
/// </summary>
public sealed record PortfolioQuery(
    Guid TenantId,
    Guid CurrentUserId,
    bool ViewAll,
    Guid? OrganizationUnitId,
    string? Status,
    string? Search = null,
    Guid? InvolvedUserId = null,
    string? Type = null,
    string? ApprovalStatus = null,
    string? Priority = null);


/// <summary>One project row of the portfolio page: only what the page shows, filters, groups and decides its buttons by (with the words it prints for the unit and the manager).
/// <c>IsTeamMember</c> says whether the caller is on the project's team (the page lets team members edit).</summary>
public sealed record PortfolioOverviewProject(
    Guid Id, string Name, string Code,
    Nexus.ProjectManagement.Core.Domain.ProjectType Type,
    Nexus.ProjectManagement.Core.Domain.ProjectStatus Status,
    NexusCore.Application.Approvals.ApprovalStatus ApprovalStatus,
    DateOnly? StartDate, DateOnly? EndDate,
    Guid? OrganizationUnitId, Guid? ManagerUserId, Guid? OwnerUserId,
    bool IsTeamMember,
    string? UnitPath = null, string? ManagerLabel = null);

/// <summary>One action row of the portfolio page: only what the page shows, filters and groups by.</summary>
public sealed record PortfolioOverviewAction(
    Guid Id, string Title,
    Nexus.Actions.Domain.ActionStatus Status,
    DateOnly? StartDate, DateOnly? EndDate,
    Guid OrganizationUnitId, Guid? ResponsibleUserId,
    string? UnitPath = null, string? ResponsibleLabel = null);

/// <summary>Everything the portfolio page needs, in one answer: the projects (archived ones left out) and actions the caller may see.</summary>
public sealed record PortfolioOverviewDto(IReadOnlyList<PortfolioOverviewProject> Projects, IReadOnlyList<PortfolioOverviewAction> Actions);

/// <summary>The number on the portfolio's menu item: approved projects the caller may see that are past their end date and not completed.</summary>
public sealed record PortfolioCountsDto(int OverdueProjects);

// ---------------------------------------------------------------------------------------------------- management dashboard
// Each DTO holds only what its part of the dashboard draws; every number is computed here (by the database where it can be).

/// <summary>The cards on top of the dashboard. <c>ActiveProjectsPercent</c> is the rounded share of active projects among all visible ones.</summary>
public sealed record DashboardSummaryDto(int TotalProjects, int TotalActions, int ActiveProjects, int ActiveProjectsPercent, int OpenActions);

/// <summary>One slice of the projects-by-status chart. <c>Status</c> is InProgress, Planning, Completed or OnHold (the chart's own categories).</summary>
public sealed record DashboardStatusCountDto(string Status, int Count);

/// <summary>The dashboard's charts (today the one chart: how the visible projects divide by work status).</summary>
public sealed record DashboardChartsDto(IReadOnlyList<DashboardStatusCountDto> ProjectsByStatus);

/// <summary>The cards and the chart together: one request, one count of the visible projects by status that both are drawn from.</summary>
public sealed record DashboardOverviewDto(DashboardSummaryDto Summary, DashboardChartsDto Charts);

public sealed record DashboardAgendaProjectDto(
    Guid Id, string Name, Nexus.ProjectManagement.Core.Domain.ProjectStatus Status, DateOnly? StartDate, DateOnly? EndDate);

public sealed record DashboardAgendaActionDto(
    Guid Id, string Title, Nexus.Actions.Domain.ActionStatus Status, DateOnly? StartDate, DateOnly? EndDate);

/// <summary>What runs on one day: the projects and actions whose start-to-end span contains it (the panel beside the calendar).</summary>
public sealed record DashboardDailyAgendaDto(
    DateOnly Date, int ProjectCount, int ActionCount,
    IReadOnlyList<DashboardAgendaProjectDto> Projects, IReadOnlyList<DashboardAgendaActionDto> Actions);
