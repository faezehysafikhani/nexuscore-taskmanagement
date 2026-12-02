using Nexus.ProjectManagement.Core.Domain;
using NexusCore.Application.Approvals;

namespace Nexus.ProjectManagement.Core.Application;

/// <summary>
/// Who may see which projects, as plain data a repository can turn into a database filter (the portfolio's visibility rule, see
/// PortfolioService): everything for <see cref="All"/>; otherwise the projects the user owns (<see cref="ByOwner"/>) or manages
/// (<see cref="ByManager"/>), the ones granted by id, and the ones in a granted organisation unit. Archived projects are never included.
/// </summary>
public sealed record ProjectVisibilityScope(
    Guid TenantId, Guid UserId, bool All, bool ByOwner, bool ByManager,
    IReadOnlyCollection<Guid> ProjectIds, IReadOnlyCollection<Guid> OrganizationUnitIds);

/// <summary>How many visible projects have this work status and approval status (one row per combination).</summary>
public sealed record ProjectStatusCount(ProjectStatus Status, ApprovalStatus ApprovalStatus, int Count);

/// <summary>A day's projects: the newest <c>Items</c> (at most the number asked for) and how many run that day in all.</summary>
public sealed record ProjectsOnDay(IReadOnlyList<ProjectOnDay> Items, int Total);

/// <summary>What the dashboard's day panel shows about a project running on a day (plus the approval state, for the repair of a stale "pending").</summary>
/// <summary>One line of the portfolio overview: only what the list prints (no charter, goal or other long text), read without tracking.</summary>
public sealed record ProjectOverviewRow(
    Guid Id, string Name, string Code, ProjectType Type, ProjectStatus Status, ApprovalStatus ApprovalStatus,
    DateOnly? StartDate, DateOnly? EndDate, Guid? OrganizationUnitId, Guid? ManagerUserId, Guid? OwnerUserId, DateTimeOffset CreatedAtUtc);

public sealed record ProjectOnDay(Guid Id, string Name, ProjectStatus Status, ApprovalStatus ApprovalStatus, DateOnly? StartDate, DateOnly? EndDate, DateTimeOffset CreatedAtUtc);
