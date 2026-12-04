using Nexus.ProjectManagement.Core.Application;
using NexusCore.Application.Identity.Permissions;
using NexusCore.SharedKernel.Results;

namespace Nexus.Integrations.ProjectAccess.Application;

/// <summary>Whoever is responsible for an activity or task has to be on the project: its owner, its manager or a team member.</summary>
public sealed class ProjectResponsibleValidator(
    IProjectRepository projects,
    IProjectMembershipReader? membership = null) : IItemResponsibleValidator
{
    public async Task<Error?> CheckAsync(Guid projectId, Guid? responsibleUserId, CancellationToken cancellationToken)
    {
        if (responsibleUserId is not { } userId)
        {
            return null;
        }

        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        if (project is null || userId == project.OwnerUserId || userId == project.ManagerUserId)
        {
            return null;
        }

        return membership is not null && (await membership.ListProjectIdsForUserAsync(project.TenantId, userId, cancellationToken)).Contains(projectId)
            ? null
            : Error.Validation("The responsible person must be a member of the project team.");
    }
}
