using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nexus.Integrations.ProjectAccess.Application;
using Nexus.Integrations.ProjectAccess.Permissions;
using Nexus.ProjectManagement.Core.Application;
using NexusCore.Application.Identity.Permissions;

namespace Nexus.Integrations.ProjectAccess;

public static class DependencyInjection
{
    /// <summary>
    /// Optional project roles. Requires AddProjectManagementCore(); Core does not require this in return.
    /// With <c>Features:ProjectAccess:Enabled</c> off (the default) nothing is registered, so no permission is decided per
    /// project and the host behaves exactly as without this module. Pair it with AddProjectAccessInfrastructure.
    /// </summary>
    public static IServiceCollection AddProjectAccess(this IServiceCollection services, IConfiguration configuration)
    {
        if (!configuration.IsProjectAccessEnabled())
        {
            return services;
        }

        // From here on the per-project permissions modules declare are decided per project in this host.
        services.ActivatePermissionScope(PermissionScope.Project);
        services.AddSingleton<IPermissionCatalog, ProjectAccessPermissionCatalog>();
        services.AddSingleton<ProjectScopedPermissions>();
        services.AddScoped<ProjectPermissionResolver>();
        services.AddScoped<IScopedPermissionDecider>(provider => provider.GetRequiredService<ProjectPermissionResolver>());
        services.AddScoped<IItemResponsibleValidator, ProjectResponsibleValidator>();
        services.AddScoped<IProjectAccessService, ProjectAccessService>();
        services.AddScoped<IProjectDeletionParticipant, ProjectAccessProjectDeletionParticipant>();

        services.AddAuthorization(options =>
        {
            foreach (var permission in ProjectAccessPermissions.All)
            {
                options.AddPolicy(permission.Name, policy =>
                    policy.RequireAuthenticatedUser().AddRequirements(new PermissionRequirement(permission.Name)));
            }
        });

        return services;
    }
}
