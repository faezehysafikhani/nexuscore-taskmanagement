using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nexus.Integrations.ProjectAccess.Domain;

namespace Nexus.Integrations.ProjectAccess.Infrastructure.Configurations;

public sealed class ProjectRoleDefinitionConfiguration : IEntityTypeConfiguration<ProjectRoleDefinition>
{
    public void Configure(EntityTypeBuilder<ProjectRoleDefinition> builder)
    {
        builder.ToTable("ProjectRoleDefinitions", "project_access");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Key).HasMaxLength(40).IsRequired();
        builder.Property(x => x.Title).HasMaxLength(120).IsRequired();
        builder.HasIndex(x => new { x.TenantId, x.Key }).IsUnique();

        builder.HasMany(x => x.Permissions).WithOne().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Permissions).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class ProjectRolePermissionConfiguration : IEntityTypeConfiguration<ProjectRolePermission>
{
    public void Configure(EntityTypeBuilder<ProjectRolePermission> builder)
    {
        builder.ToTable("ProjectRolePermissions", "project_access");
        builder.HasKey(x => new { x.RoleId, x.PermissionName });
        builder.Property(x => x.PermissionName).HasMaxLength(128).IsRequired();
    }
}

public sealed class ProjectRoleOverrideConfiguration : IEntityTypeConfiguration<ProjectRoleOverride>
{
    public void Configure(EntityTypeBuilder<ProjectRoleOverride> builder)
    {
        builder.ToTable("ProjectRoleOverrides", "project_access");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.PermissionName).HasMaxLength(128).IsRequired();
        builder.HasIndex(x => new { x.ProjectId, x.RoleId, x.PermissionName }).IsUnique();
        builder.HasIndex(x => x.ProjectId);
    }
}
