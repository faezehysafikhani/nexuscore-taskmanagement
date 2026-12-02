namespace Nexus.ProjectManagement.Core.Application;

/// <summary>
/// Optional: the words the portfolio page prints for what it lists - the full path of an organisation unit and a person's label - so the
/// page needs neither the whole unit tree nor the list of users. Installed by an integration that knows the organisation and the people
/// (Portfolio itself knows neither); with none installed the rows simply carry no names.
/// </summary>
public interface IPortfolioNames
{
    /// <summary>The path ("Company &gt; Unit") of each of these units, by unit id (an unknown unit is left out).</summary>
    Task<IReadOnlyDictionary<Guid, string>> UnitPathsAsync(Guid tenantId, IReadOnlyCollection<Guid> unitIds, CancellationToken cancellationToken);

    /// <summary>How each of these people is shown (their user name, else their display name), by user id (an unknown user is left out).</summary>
    Task<IReadOnlyDictionary<Guid, string>> PersonLabelsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);
}
