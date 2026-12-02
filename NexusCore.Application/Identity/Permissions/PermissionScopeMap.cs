namespace NexusCore.Application.Identity.Permissions;

/// <summary>
/// The <see cref="PermissionScope"/> each permission has in this host, read once from every installed module's catalogue.
/// A permission no catalogue declares (for example one left in the database by a module this host no longer
/// installs) is <see cref="PermissionScope.Global"/>, which is what every permission was before scopes existed - and so is one
/// whose declared scope this host has not activated (see <see cref="ActivePermissionScopes"/>). Without an
/// <see cref="ActivePermissionScopes"/> every declared scope counts, which is what a unit test of the map wants.
/// </summary>
public sealed class PermissionScopeMap
{
    private readonly Dictionary<string, PermissionScope> _scopes;

    public PermissionScopeMap(IEnumerable<IPermissionCatalog> catalogs, ActivePermissionScopes? active = null) =>
        _scopes = catalogs
            .SelectMany(catalog => catalog.GetPermissions())
            .GroupBy(definition => definition.Name, StringComparer.Ordinal)
            .Select(group => group.First())
            .Where(definition => active is null || active.IsActive(definition.Scope))
            .ToDictionary(definition => definition.Name, definition => definition.Scope, StringComparer.Ordinal);

    public PermissionScope Of(string permissionName) =>
        _scopes.TryGetValue(permissionName, out var scope) ? scope : PermissionScope.Global;
}
