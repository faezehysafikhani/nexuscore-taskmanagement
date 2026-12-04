using Microsoft.EntityFrameworkCore;

namespace Nexus.Integrations.CommercialWork;

/// <summary>The commercial edition's own tables (schema commercial_work); nothing of the other modules is mapped here.</summary>
public sealed class CommercialWorkDbContext(DbContextOptions<CommercialWorkDbContext> options) : DbContext(options)
{
    public const string Schema = "commercial_work";

    public DbSet<DeadlineExtensionRequest> ExtensionRequests => Set<DeadlineExtensionRequest>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<DeadlineExtensionRequest>(e =>
        {
            e.ToTable("DeadlineExtensionRequests");
            e.HasKey(x => x.Id);
            e.Property(x => x.Reason).HasMaxLength(1000);
            e.Property(x => x.DecisionNote).HasMaxLength(1000);
            e.HasIndex(x => new { x.TenantId, x.TaskId });
            e.HasIndex(x => new { x.TenantId, x.RequestedByUserId });
        });
    }
}
