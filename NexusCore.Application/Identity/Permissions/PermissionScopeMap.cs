namespace NexusCore.Application.Identity.Permissions;

/// <summary>
/// The <see cref="PermissionScope"/> of each permission, read once from every installed module's catalogue.
/// A permission no catalogue declares (for example one left in the database by a module this host no longer
/// installs) is <see cref="PermissionScope.Global"/>, which is what every permission was before scopes existed.
/// </summary>
public sealed class PermissionScopeMap
{
    private readonly Dictionary<string, PermissionScope> _scopes;

    public PermissionScopeMap(IEnumerable<IPermissionCatalog> catalogs) =>
        _scopes = catalogs
            .SelectMany(catalog => catalog.GetPermissions())
            .GroupBy(definition => definition.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Scope, StringComparer.Ordinal);

    public PermissionScope Of(string permissionName) =>
        _scopes.TryGetValue(permissionName, out var scope) ? scope : PermissionScope.Global;
}
