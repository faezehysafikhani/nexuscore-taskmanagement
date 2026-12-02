using Nexus.Organization.Application;
using Nexus.ProjectManagement.Core.Application;
using NexusCore.Application.Identity.Interfaces;

namespace Nexus.Integrations.ProjectVisibility.Application;

/// <summary>
/// The portfolio's names, from the organisation chart (a unit's full path, the same one the chart shows) and the user directory. Only the
/// units and people the portfolio is about to list are looked up - the units in one read (they are few), the people by their ids.
/// </summary>
public sealed class PortfolioNames(IOrganizationUnitRepository? units = null, IUserDirectory? users = null) : IPortfolioNames
{
    public async Task<IReadOnlyDictionary<Guid, string>> UnitPathsAsync(Guid tenantId, IReadOnlyCollection<Guid> unitIds, CancellationToken cancellationToken)
    {
        if (units is null || unitIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var paths = OrganizationPaths.For(await units.ListAsync(tenantId, cancellationToken));
        return unitIds.Distinct().Where(paths.ContainsKey).ToDictionary(id => id, id => paths[id].Path);
    }

    public async Task<IReadOnlyDictionary<Guid, string>> PersonLabelsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        if (users is null || userIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        return (await users.GetUsersAsync(userIds.Distinct().ToList(), cancellationToken))
            .ToDictionary(user => user.Id, user => string.IsNullOrWhiteSpace(user.Username) ? user.DisplayName : user.Username);
    }
}
