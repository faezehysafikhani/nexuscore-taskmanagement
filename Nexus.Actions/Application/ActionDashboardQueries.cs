using Nexus.Actions.Domain;

namespace Nexus.Actions.Application;

/// <summary>
/// Who may see which actions, as plain data a repository can turn into a database filter (the portfolio's visibility rule, see
/// PortfolioService): everything for <see cref="All"/>; otherwise the actions the user owns, is responsible for or approves (each
/// switched by its flag), the ones granted by id, in a granted organisation unit, or in a granted project.
/// </summary>
public sealed record ActionVisibilityScope(
    Guid TenantId, Guid UserId, bool All, bool ByOwner, bool ByResponsible, bool ByApprovers,
    IReadOnlyCollection<Guid> ActionIds, IReadOnlyCollection<Guid> OrganizationUnitIds, IReadOnlyCollection<Guid> ProjectIds);

/// <summary>How many visible actions have this status.</summary>
public sealed record ActionStatusCount(ActionStatus Status, int Count);

/// <summary>A day's actions: the newest <c>Items</c> (at most the number asked for) and how many run that day in all.</summary>
public sealed record ActionsOnDay(IReadOnlyList<ActionOnDay> Items, int Total);

/// <summary>What the dashboard's day panel shows about an action running on a day.</summary>
/// <summary>One line of the portfolio overview: only what the list prints, read without tracking.</summary>
public sealed record ActionOverviewRow(
    Guid Id, string Title, ActionStatus Status, DateOnly? StartDate, DateOnly? EndDate, Guid OrganizationUnitId, Guid? ResponsibleUserId, DateTimeOffset CreatedAtUtc);

public sealed record ActionOnDay(Guid Id, string Title, ActionStatus Status, DateOnly? StartDate, DateOnly? EndDate, DateTimeOffset CreatedAtUtc);
