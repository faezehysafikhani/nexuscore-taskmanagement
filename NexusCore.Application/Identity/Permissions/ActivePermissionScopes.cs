using Microsoft.Extensions.DependencyInjection;

namespace NexusCore.Application.Identity.Permissions;

/// <summary>
/// The permission scopes this host decides at their own level. <see cref="PermissionScope.Global"/> always is. A scope a module
/// declares for its permissions (<see cref="PermissionDefinition.Scope"/>) is only in force once something installed in the host
/// activates it - until then those permissions stay global here, exactly as before the scope existed. This keeps a declaration
/// in a module's catalogue from changing a host that has not installed what decides it.
/// </summary>
public sealed class ActivePermissionScopes
{
    private readonly HashSet<PermissionScope> _active = [PermissionScope.Global];

    public bool IsActive(PermissionScope scope) => _active.Contains(scope);

    public void Activate(PermissionScope scope) => _active.Add(scope);
}

public static class ActivePermissionScopesServiceCollectionExtensions
{
    /// <summary>Makes <paramref name="scope"/> count in this host. Safe to call from any module, in any order, any number of times.</summary>
    public static IServiceCollection ActivatePermissionScope(this IServiceCollection services, PermissionScope scope)
    {
        services.EnsureActivePermissionScopes().Activate(scope);
        return services;
    }

    /// <summary>The single instance every registration shares, created on first use.</summary>
    internal static ActivePermissionScopes EnsureActivePermissionScopes(this IServiceCollection services)
    {
        if (services.FirstOrDefault(descriptor => descriptor.ServiceType == typeof(ActivePermissionScopes))?.ImplementationInstance
            is ActivePermissionScopes existing)
        {
            return existing;
        }

        var created = new ActivePermissionScopes();
        services.AddSingleton(created);
        return created;
    }
}
