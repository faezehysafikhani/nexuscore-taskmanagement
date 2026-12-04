using Microsoft.EntityFrameworkCore;

namespace Nexus.Integrations.CommercialWork;

/// <summary>The commercial edition's own tables (schema commercial_work); nothing of the other modules is mapped here.</summary>
public sealed class CommercialWorkDbContext(DbContextOptions<CommercialWorkDbContext> options) : DbContext(options)
{
    public const string Schema = "commercial_work";

    public DbSet<DeadlineExtensionRequest> ExtensionRequests => Set<DeadlineExtensionRequest>();

    public DbSet<PoolTask> PoolTasks => Set<PoolTask>();
    public DbSet<Objective> Objectives => Set<Objective>();
    public DbSet<KeyResult> KeyResults => Set<KeyResult>();
    public DbSet<KeyResultTask> KeyResultTasks => Set<KeyResultTask>();
    public DbSet<KeyResultCheckIn> KeyResultCheckIns => Set<KeyResultCheckIn>();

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
        modelBuilder.Entity<Objective>(e =>
        {
            e.ToTable("Objectives");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(300);
            e.Property(x => x.Description).HasMaxLength(2000);
            e.HasIndex(x => new { x.TenantId, x.Status });
        });
        modelBuilder.Entity<KeyResult>(e =>
        {
            e.ToTable("KeyResults");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(300);
            e.Property(x => x.Unit).HasMaxLength(30);
            e.HasIndex(x => x.ObjectiveId);
        });
        modelBuilder.Entity<KeyResultTask>(e =>
        {
            e.ToTable("KeyResultTasks");
            e.HasKey(x => new { x.KeyResultId, x.TaskId });
            e.HasIndex(x => x.TaskId);
        });
        modelBuilder.Entity<KeyResultCheckIn>(e =>
        {
            e.ToTable("KeyResultCheckIns");
            e.HasKey(x => x.Id);
            e.Property(x => x.Note).HasMaxLength(1000);
            e.HasIndex(x => x.KeyResultId);
        });
        modelBuilder.Entity<PoolTask>(e =>
        {
            e.ToTable("PoolTasks");
            e.HasKey(x => x.TaskId);
            e.HasIndex(x => new { x.TenantId, x.ClaimedByUserId });
        });
    }
}
