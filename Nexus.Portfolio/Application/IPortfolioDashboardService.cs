using Nexus.Portfolio.Application.Dtos;
using NexusCore.SharedKernel.Results;

namespace Nexus.Portfolio.Application;

/// <summary>
/// The management dashboard's data, one small answer per part of the page. Everything is computed here, by the database, within what
/// the caller may see (same visibility rule as the portfolio): no project or action is sent to the client for the cards or the chart.
/// </summary>
public interface IPortfolioDashboardService
{
    /// <summary>The cards: visible projects, actions, active projects (and their share) and open actions.</summary>
    Task<Result<DashboardSummaryDto>> GetSummaryAsync(PortfolioQuery query, CancellationToken cancellationToken);

    /// <summary>The charts' numbers.</summary>
    Task<Result<DashboardChartsDto>> GetChartsAsync(PortfolioQuery query, CancellationToken cancellationToken);

    /// <summary>The cards and the charts' numbers in one answer: the visible projects are counted by status once, and both are made from that.</summary>
    Task<Result<DashboardOverviewDto>> GetOverviewAsync(PortfolioQuery query, CancellationToken cancellationToken);

    /// <summary>The projects and actions that run on <paramref name="day"/>.</summary>
    Task<Result<DashboardDailyAgendaDto>> GetDailyAgendaAsync(PortfolioQuery query, DateOnly day, CancellationToken cancellationToken);
}
