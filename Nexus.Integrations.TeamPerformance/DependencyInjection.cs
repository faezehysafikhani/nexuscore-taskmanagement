using Microsoft.Extensions.DependencyInjection;

namespace Nexus.Integrations.TeamPerformance;

public static class DependencyInjection
{
    /// <summary>
    /// The performance report and the attention list along the organization structure (commercial edition). Needs Task Management
    /// and the organization structure. Adds no tables; map with MapTeamPerformanceEndpoints (each route only where its feature is on).
    /// </summary>
    public static IServiceCollection AddTeamPerformance(this IServiceCollection services)
    {
        services.AddScoped<ITeamPerformanceService, TeamPerformanceService>();
        return services;
    }
}
