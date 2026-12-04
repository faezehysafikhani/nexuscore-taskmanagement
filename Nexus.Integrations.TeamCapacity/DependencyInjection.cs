using Microsoft.Extensions.DependencyInjection;

namespace Nexus.Integrations.TeamCapacity;

public static class DependencyInjection
{
    /// <summary>
    /// Team capacity along the organization structure (commercial edition). Needs Task Management and the organization
    /// structure. Adds no tables and no permissions; map with MapTeamCapacityEndpoints (a no-op unless the host turns the
    /// TeamCapacity feature on).
    /// </summary>
    public static IServiceCollection AddTeamCapacity(this IServiceCollection services)
    {
        services.AddScoped<ITeamCapacityService, TeamCapacityService>();
        return services;
    }
}
