using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Nexus.Integrations.ProjectAccess.Application;
using Nexus.Integrations.ProjectAccess.Application.Dtos;
using Nexus.Integrations.ProjectAccess.Permissions;
using NexusCore.Application.Common;

namespace Nexus.Integrations.ProjectAccess.Endpoints;

public static class ProjectAccessEndpoints
{
    /// <summary>
    /// The project routes only need a signed-in user: what each caller may do in a given project is decided by the service
    /// (the per-project permission policy cannot know the project). The template routes are organization-wide, so a policy guards them.
    /// </summary>
    public static IEndpointRouteBuilder MapProjectAccessEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/project-management/access").WithTags("Project Access").RequireAuthorization();

        group.MapGet("/templates", async (IProjectAccessService service, CancellationToken cancellationToken) =>
                (await service.GetTemplatesAsync(cancellationToken)).ToApiResult())
            .RequireAuthorization(ProjectAccessPermissions.ManageTemplates);

        group.MapPut("/templates/{roleKey}", async (string roleKey, SetRoleTemplateRequest request, IProjectAccessService service, CancellationToken cancellationToken) =>
                (await service.SetTemplateAsync(roleKey, request, cancellationToken)).ToApiResult())
            .RequireAuthorization(ProjectAccessPermissions.ManageTemplates);

        group.MapGet("/projects/{projectId:guid}", async (Guid projectId, IProjectAccessService service, CancellationToken cancellationToken) =>
            (await service.GetProjectAsync(projectId, cancellationToken)).ToApiResult());

        group.MapPut("/projects/{projectId:guid}/roles/{roleKey}/overrides",
            async (Guid projectId, string roleKey, SetRoleOverridesRequest request, IProjectAccessService service, CancellationToken cancellationToken) =>
                (await service.SetOverridesAsync(projectId, roleKey, request, cancellationToken)).ToApiResult());

        group.MapDelete("/projects/{projectId:guid}/roles/{roleKey}/overrides",
            async (Guid projectId, string roleKey, IProjectAccessService service, CancellationToken cancellationToken) =>
                (await service.ResetOverridesAsync(projectId, roleKey, cancellationToken)).ToApiResult());

        group.MapDelete("/projects/{projectId:guid}/overrides", async (Guid projectId, IProjectAccessService service, CancellationToken cancellationToken) =>
            (await service.ResetOverridesAsync(projectId, null, cancellationToken)).ToApiResult());

        group.MapGet("/projects/{projectId:guid}/me", async (Guid projectId, IProjectAccessService service, CancellationToken cancellationToken) =>
            (await service.GetMyPermissionsAsync(projectId, cancellationToken)).ToApiResult());

        return app;
    }
}
