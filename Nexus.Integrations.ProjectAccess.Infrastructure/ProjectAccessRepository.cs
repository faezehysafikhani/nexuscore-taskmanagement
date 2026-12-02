using Microsoft.EntityFrameworkCore;
using Nexus.Integrations.ProjectAccess.Application;
using Nexus.Integrations.ProjectAccess.Domain;

namespace Nexus.Integrations.ProjectAccess.Infrastructure;

public sealed class ProjectAccessRepository(ProjectAccessDbContext dbContext) : IProjectAccessRepository
{
    public async Task<IReadOnlyList<ProjectRoleDefinition>> ListRolesAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.Roles.Include(role => role.Permissions)
            .Where(role => role.TenantId == tenantId)
            .OrderBy(role => role.SortOrder)
            .ToListAsync(cancellationToken);

    public async Task AddRolesAsync(IEnumerable<ProjectRoleDefinition> roles, CancellationToken cancellationToken) =>
        await dbContext.Roles.AddRangeAsync(roles, cancellationToken);

    public async Task<IReadOnlyList<ProjectRoleOverride>> ListOverridesAsync(Guid projectId, CancellationToken cancellationToken) =>
        await dbContext.Overrides.Where(row => row.ProjectId == projectId).ToListAsync(cancellationToken);

    public async Task AddOverridesAsync(IEnumerable<ProjectRoleOverride> overrides, CancellationToken cancellationToken) =>
        await dbContext.Overrides.AddRangeAsync(overrides, cancellationToken);

    public void RemoveOverrides(IEnumerable<ProjectRoleOverride> overrides) => dbContext.Overrides.RemoveRange(overrides);

    public async Task DeleteProjectOverridesAsync(Guid projectId, CancellationToken cancellationToken)
    {
        dbContext.Overrides.RemoveRange(await dbContext.Overrides.Where(row => row.ProjectId == projectId).ToListAsync(cancellationToken));
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
