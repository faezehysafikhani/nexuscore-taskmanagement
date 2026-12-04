using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NexusCore.Application.Editions;

namespace Nexus.Integrations.CommercialWork;

public static class DependencyInjection
{
    /// <summary>
    /// The commercial edition's deadline-extension requests and task pool. Their own tables (schema commercial_work) are
    /// created at start-up only for the features the host turns on; each feature's routes are mapped only where it is on
    /// (MapDeadlineExtensionEndpoints, MapTaskPoolEndpoints). A host that turns neither on registers no tables, no jobs.
    /// </summary>
    public static IServiceCollection AddCommercialWork(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<CommercialWorkDbContext>(options => options.UseSqlServer(configuration.GetConnectionString("DefaultConnection")));
        services.AddScoped<IDeadlineExtensionService, DeadlineExtensionService>();
        services.AddScoped<ITaskPoolService, TaskPoolService>();
        services.AddScoped<IOkrService, OkrService>();
        services.TryAddSingletonClock();

        var steps = new List<(string, string)>();
        if (EditionFeatures.IsEnabled(configuration, CommercialFeature.DeadlineExtensions))
        {
            steps.Add((nameof(CommercialWorkSchema.ExtensionsSql), CommercialWorkSchema.ExtensionsSql));
        }

        if (EditionFeatures.IsEnabled(configuration, CommercialFeature.TaskPool))
        {
            steps.Add((nameof(CommercialWorkSchema.PoolSql), CommercialWorkSchema.PoolSql));
        }

        if (EditionFeatures.IsEnabled(configuration, CommercialFeature.Okr))
        {
            steps.Add((nameof(CommercialWorkSchema.OkrSql), CommercialWorkSchema.OkrSql));
        }

        if (steps.Count > 0)
        {
            services.AddHostedService(p => new CommercialWorkSchemaPatcher(p.GetRequiredService<IServiceScopeFactory>(), p.GetRequiredService<ILogger<CommercialWorkSchemaPatcher>>(), steps));
        }

        return services;
    }

    private static void TryAddSingletonClock(this IServiceCollection services) =>
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(services, TimeProvider.System);
}
