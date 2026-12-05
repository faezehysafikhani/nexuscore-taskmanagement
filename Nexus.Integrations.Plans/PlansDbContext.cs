using Microsoft.EntityFrameworkCore;

namespace Nexus.Integrations.Plans;

/// <summary>The plans' own tables (schema plans); nothing of the other modules is mapped here.</summary>
public sealed class PlansDbContext(DbContextOptions<PlansDbContext> options) : DbContext(options)
{
    public const string Schema = "plans";

    public DbSet<Plan> Plans => Set<Plan>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<PlanOrder> Orders => Set<PlanOrder>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<Plan>(e =>
        {
            e.ToTable("Plans");
            e.HasKey(x => x.Id);
            e.Property(x => x.Code).HasMaxLength(50);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.FeaturesCsv).HasMaxLength(1000);
            e.Property(x => x.MonthlyPrice).HasPrecision(18, 0);
            e.Property(x => x.YearlyPrice).HasPrecision(18, 0);
            e.HasIndex(x => x.Code).IsUnique();
        });
        modelBuilder.Entity<PlanOrder>(e =>
        {
            e.ToTable("Orders");
            e.HasKey(x => x.Id);
            e.Property(x => x.PlanCode).HasMaxLength(50);
            e.Property(x => x.PlanName).HasMaxLength(100);
            e.Property(x => x.Reference).HasMaxLength(300);
            e.Property(x => x.DecisionNote).HasMaxLength(500);
            e.Property(x => x.Subtotal).HasPrecision(18, 0);
            e.Property(x => x.Tax).HasPrecision(18, 0);
            e.Property(x => x.Total).HasPrecision(18, 0);
            e.Property(x => x.TaxPercent).HasPrecision(5, 2);
            e.HasIndex(x => new { x.TenantId, x.Status });
        });
        modelBuilder.Entity<Subscription>(e =>
        {
            e.ToTable("Subscriptions");
            e.HasKey(x => x.TenantId);
            e.HasIndex(x => x.PlanId);
        });
    }
}
