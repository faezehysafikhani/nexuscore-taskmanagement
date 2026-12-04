using Nexus.ProjectManagement.Core.Domain;
using Nexus.ProjectManagement.Core.Permissions;
using NexusCore.SharedKernel.Interfaces;

namespace Nexus.ProjectManagement.Core.Application;

/// <summary>
/// Whether the signed-in person may see a project at all - the portfolio's own rule, applied to opening one project: the projects they
/// own, manage, are on the team of, whose unit they head or whose approval waits for them (whatever the installed
/// <see cref="IVisibilityProvider"/>s and the organisation's visibility switches allow); whoever sees the whole portfolio or manages
/// all projects sees every one. Without a signed-in person (internal work) nothing is held back.
/// </summary>
public sealed class ProjectVisibilityCheck(
    ICurrentUserContext currentUser,
    IEnumerable<IVisibilityProvider>? providers = null,
    IVisibilityRules? rules = null)
{
    /// <summary>The permission that shows the whole portfolio (Portfolio module); named here because Core does not depend on it.</summary>
    private const string ViewAllPortfolio = "Portfolio.ViewAll";

    public async Task<bool> CanSeeAsync(Project project, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
        {
            return true;
        }

        if (currentUser.HasPermission(ProjectPermissions.ManageAll) || currentUser.HasPermission(ViewAllPortfolio))
        {
            return true;
        }

        var switches = rules is null ? VisibilityRules.AllOn : await rules.GetAsync(project.TenantId, cancellationToken);
        if ((switches.ViewByOwner && project.OwnerUserId == userId) || (switches.ViewByManagerOrResponsible && project.ManagerUserId == userId))
        {
            return true;
        }

        foreach (var provider in providers ?? [])
        {
            var grant = await provider.GetGrantAsync(project.TenantId, userId, cancellationToken);
            if (grant.ProjectIds.Contains(project.Id) || (project.OrganizationUnitId is { } unit && grant.OrganizationUnitIds.Contains(unit)))
            {
                return true;
            }
        }

        return false;
    }
}
