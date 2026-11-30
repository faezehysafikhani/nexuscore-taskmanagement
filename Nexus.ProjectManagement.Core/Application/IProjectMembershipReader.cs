namespace Nexus.ProjectManagement.Core.Application;

/// <summary>
/// Optional: which projects a user is a team member of, for modules that need to know it without depending on the Team module
/// (an integration that knows Team registers it). With none registered nobody is a team member of anything.
/// </summary>
public interface IProjectMembershipReader
{
    Task<IReadOnlySet<Guid>> ListProjectIdsForUserAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);
}
