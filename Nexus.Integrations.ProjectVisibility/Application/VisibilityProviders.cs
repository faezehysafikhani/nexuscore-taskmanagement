using Nexus.Organization.Application;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Team.Application;
using Nexus.Workflow.Application;
using Nexus.Workflow.Domain;
using NexusCore.Application.Identity.Interfaces;

namespace Nexus.Integrations.ProjectVisibility.Application;

/// <summary>A project's team members can see the project (and, through it, the project's actions).</summary>
public sealed class TeamMembershipVisibilityProvider(ITeamRepository? teamRepository = null, IVisibilityRules? rules = null) : IVisibilityProvider
{
    public async Task<VisibilityGrant> GetGrantAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        if (teamRepository is null || (rules is not null && !(await rules.GetAsync(tenantId, cancellationToken)).ViewByResources))
        {
            return VisibilityGrant.None;
        }

        var projects = await teamRepository.ListProjectIdsForUserAsync(tenantId, userId, cancellationToken);
        return new VisibilityGrant(projects.ToHashSet(), new HashSet<Guid>(), new HashSet<Guid>());
    }
}

/// <summary>
/// The manager of an organisation unit (named on the unit, or holding its manager post in the organization
/// chart) sees the work of that unit and of every unit below it - so
/// whoever manages a top-level unit (the root of a branch of the chart) sees the whole branch. An
/// inactive unit still counts: its history does not disappear from its manager.
/// </summary>
public sealed class OrganizationUnitManagerVisibilityProvider(IOrganizationUnitRepository? organizationRepository = null, IVisibilityRules? rules = null, IOrgUnitHeads? chartHeads = null) : IVisibilityProvider
{
    public async Task<VisibilityGrant> GetGrantAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        if (organizationRepository is null || (rules is not null && !(await rules.GetAsync(tenantId, cancellationToken)).ViewByOrgHeads))
        {
            return VisibilityGrant.None;
        }

        var units = await organizationRepository.ListAsync(tenantId, cancellationToken);
        var childrenOf = units.Where(u => u.ParentUnitId is not null).ToLookup(u => u.ParentUnitId!.Value, u => u.Id);

        var visible = new HashSet<Guid>();
        // Heads from the organization chart (the manager post of a unit, the head of a company), and the
        // manager named on the unit itself.
        var headed = chartHeads is null ? [] : await chartHeads.UnitsHeadedByAsync(tenantId, userId, cancellationToken);
        var stack = new Stack<Guid>(units.Where(u => u.ManagerUserId == userId).Select(u => u.Id).Concat(headed).Distinct());
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (!visible.Add(id))
            {
                continue; // already walked - also what stops a parent chain that loops
            }

            foreach (var child in childrenOf[id])
            {
                stack.Push(child);
            }
        }

        return new VisibilityGrant(new HashSet<Guid>(), new HashSet<Guid>(), visible);
    }
}

/// <summary>
/// Whoever has to approve a project or an action - including as a substitute - can see it while it
/// waits for them. Only the subject types that are themselves a project or an action carry over:
/// a risk or a document awaiting approval does not say which project it belongs to here.
/// </summary>
public sealed class PendingApprovalVisibilityProvider(IWorkflowInstanceService? workflowService = null, IVisibilityRules? rules = null) : IVisibilityProvider
{
    public const string ProjectSubjectType = "Project";
    public const string ActionSubjectType = "Action";

    public async Task<VisibilityGrant> GetGrantAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        if (workflowService is null || (rules is not null && !(await rules.GetAsync(tenantId, cancellationToken)).ViewByApprovers))
        {
            return VisibilityGrant.None;
        }

        var pending = await workflowService.ListPendingForApproverAsync(tenantId, userId, cancellationToken);
        if (!pending.IsSuccess)
        {
            return VisibilityGrant.None;
        }

        var open = pending.Value!.Where(i => i.Status == WorkflowInstanceStatus.InProgress).ToList();
        return new VisibilityGrant(
            open.Where(i => i.SubjectType == ProjectSubjectType).Select(i => i.SubjectId).ToHashSet(),
            open.Where(i => i.SubjectType == ActionSubjectType).Select(i => i.SubjectId).ToHashSet(),
            new HashSet<Guid>());
    }
}

/// <summary>Which projects a user is a team member of, read from the Team module for modules that must not depend on it (Portfolio).</summary>
public sealed class TeamProjectMembershipReader(ITeamRepository? teamRepository = null) : IProjectMembershipReader
{
    public async Task<IReadOnlySet<Guid>> ListProjectIdsForUserAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
        teamRepository is null
            ? new HashSet<Guid>()
            : (await teamRepository.ListProjectIdsForUserAsync(tenantId, userId, cancellationToken)).ToHashSet();
}
