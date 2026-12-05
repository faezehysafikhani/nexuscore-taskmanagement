using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NexusCore.Application.Editions;

namespace Nexus.Integrations.Plans;

public static class DependencyInjection
{
    /// <summary>
    /// The commercial edition's plans and subscriptions. Registers nothing unless the host turns <see cref="CommercialFeature.Plans"/> on;
    /// then it adds the plans' own tables (schema plans), the per-organization edition answer (<see cref="PlanAwareEditionFeatures"/>
    /// replaces the host-wide one, which stays its upper bound) and the gate to put in the pipeline with <c>UsePlanGate()</c>.
    /// Call it after the services that register the edition service.
    /// </summary>
    public static IServiceCollection AddCommercialPlans(this IServiceCollection services, IConfiguration configuration)
    {
        if (!EditionFeatures.IsEnabled(configuration, CommercialFeature.Plans))
        {
            return services;
        }

        services.AddHttpContextAccessor();
        services.AddDbContext<PlansDbContext>(options => options.UseSqlServer(configuration.GetConnectionString("DefaultConnection")));
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<PlanStateStore>();
        services.AddScoped<ITenantMembershipGateway, TenantMembershipGateway>();
        services.AddScoped<IPlanService, PlanService>();
        services.Replace(ServiceDescriptor.Singleton<IEditionFeatures>(p =>
            new PlanAwareEditionFeatures(p.GetRequiredService<IConfiguration>(), p.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>())));
        services.AddHostedService<PlansSchemaPatcher>();
        return services;
    }
}
