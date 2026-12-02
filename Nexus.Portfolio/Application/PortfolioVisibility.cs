using Nexus.Portfolio.Application.Dtos;
using Nexus.ProjectManagement.Core.Application;

namespace Nexus.Portfolio.Application;

/// <summary>
/// The portfolio's visibility rule in one place, used by the portfolio lists and by the dashboard so the two can never disagree about
/// what a user may see. Besides what a user owns, manages or is responsible for, any installed visibility providers (team membership,
/// organisation chart, pending approvals ...) can show them more; ViewAll sees everything and skips the providers.
/// </summary>
internal static class PortfolioVisibility
{
    public static async Task<VisibilityGrant> GrantAsync(
        IEnumerable<IVisibilityProvider>? providers, PortfolioQuery query, CancellationToken cancellationToken)
    {
        if (query.ViewAll || providers is null)
        {
            return VisibilityGrant.None;
        }

        var grants = new List<VisibilityGrant>();
        foreach (var provider in providers)
        {
            grants.Add(await provider.GetGrantAsync(query.TenantId, query.CurrentUserId, cancellationToken));
        }

        return VisibilityGrant.Union(grants);
    }

    /// <summary>Which ways of seeing other people's work are switched on; all of them when nothing says otherwise.</summary>
    public static async Task<VisibilityRules> RulesAsync(IVisibilityRules? rules, PortfolioQuery query, CancellationToken cancellationToken) =>
        query.ViewAll || rules is null ? VisibilityRules.AllOn : await rules.GetAsync(query.TenantId, cancellationToken);
}
