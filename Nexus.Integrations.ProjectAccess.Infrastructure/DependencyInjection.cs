using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nexus.Integrations.ProjectAccess.Application;
using NexusCore.Infrastructure.Persistence;

namespace Nexus.Integrations.ProjectAccess.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Registers nothing while <c>Features:ProjectAccess:Enabled</c> is off, so the host has no tables or services of this module.</summary>
    public static IServiceCollection AddProjectAccessInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        if (!configuration.IsProjectAccessEnabled())
        {
            return services;
        }

        services.AddDbContext<ProjectAccessDbContext>((provider, options) =>
            options.UseSqlServer(configuration.GetConnectionString("DefaultConnection"))
                .AddInterceptors(
                    provider.GetRequiredService<AuditingInterceptor>(),
                    provider.GetRequiredService<DomainEventDispatchInterceptor>()));

        services.AddScoped<IProjectAccessUnitOfWork>(provider => provider.GetRequiredService<ProjectAccessDbContext>());
        services.AddScoped<IProjectAccessRepository, ProjectAccessRepository>();

        return services;
    }
}
