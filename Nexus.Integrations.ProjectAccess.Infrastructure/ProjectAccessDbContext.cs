using Microsoft.EntityFrameworkCore;
using Nexus.Integrations.ProjectAccess.Application;
using Nexus.Integrations.ProjectAccess.Domain;

namespace Nexus.Integrations.ProjectAccess.Infrastructure;

public sealed class ProjectAccessDbContext(DbContextOptions<ProjectAccessDbContext> options)
    : DbContext(options), IProjectAccessUnitOfWork
{
    public DbSet<ProjectRoleDefinition> Roles => Set<ProjectRoleDefinition>();
    public DbSet<ProjectRolePermission> RolePermissions => Set<ProjectRolePermission>();
    public DbSet<ProjectRoleOverride> Overrides => Set<ProjectRoleOverride>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ProjectAccessDbContext).Assembly);
    }
}
