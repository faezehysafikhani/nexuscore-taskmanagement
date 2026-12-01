using Nexus.ProjectManagement.Contracts.Application;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Permissions;
using NexusCore.SharedKernel.Interfaces;

namespace Nexus.Integrations.ProjectGovernance.Application;

/// <summary>
/// Applies a project's contract / invoice access matrix (<see cref="AccessMatrixDto"/>, kept with the project's governance settings).
/// The three kinds of people the matrix names are decided here: an administrator holds <c>Projects.ManageAll</c>, the project manager is
/// the project's manager or owner (the same rule as editing the project), and a team member is on the project's team (known through
/// <see cref="IProjectMembershipReader"/>; with none registered nobody counts as one). Managing includes seeing.
/// With no signed-in user (a background job) nothing is restricted; a project that does not exist is left to the service to answer.
/// </summary>
public sealed class GovernanceContractAccessPolicy(
    IGovernanceSettingsService settings,
    IProjectRepository projects,
    ICurrentUserContext currentUser,
    IProjectMembershipReader? membership = null) : IContractAccessPolicy
{
    public Task<bool> CanViewAsync(Guid projectId, ContractAccessArea area, CancellationToken cancellationToken) =>
        AllowedAsync(projectId, area, manage: false, cancellationToken);

    public Task<bool> CanManageAsync(Guid projectId, ContractAccessArea area, CancellationToken cancellationToken) =>
        AllowedAsync(projectId, area, manage: true, cancellationToken);

    private async Task<bool> AllowedAsync(Guid projectId, ContractAccessArea area, bool manage, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
        {
            return true;
        }

        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        if (project is null)
        {
            return true;
        }

        if (currentUser.TenantId is { } tenant && tenant != project.TenantId)
        {
            return false;
        }

        var found = await settings.GetProjectAsync(project.TenantId, projectId, cancellationToken);
        var matrix = found.IsSuccess
            ? area == ContractAccessArea.Contract ? found.Value!.ContractAccess : found.Value!.InvoiceAccess
            : new AccessMatrixDto();

        var isAdmin = currentUser.HasPermission(ProjectPermissions.ManageAll);
        var isManager = userId == project.ManagerUserId || userId == project.OwnerUserId;
        var mayManage = (isAdmin && matrix.ManageByAdmin) || (isManager && matrix.ManageByPM);
        if (mayManage || manage)
        {
            return mayManage;
        }

        if ((isAdmin && matrix.ViewByAdmin) || (isManager && matrix.ViewByPM))
        {
            return true;
        }

        return matrix.ViewByTeam && membership is not null
            && (await membership.ListProjectIdsForUserAsync(project.TenantId, userId, cancellationToken)).Contains(projectId);
    }
}
