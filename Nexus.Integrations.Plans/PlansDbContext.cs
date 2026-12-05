using Microsoft.EntityFrameworkCore;

namespace Nexus.Integrations.Plans;

/// <summary>The plans' own tables (schema plans); nothing of the other modules is mapped here.</summary>
public sealed class PlansDbContext(DbContextOptions<PlansDbContext> options) : DbContext(options)
{
    public const string Schema = "plans";

    public DbSet<Plan> Plans => Set<Plan>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();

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
        modelBuilder.Entity<Subscription>(e =>
        {
            e.ToTable("Subscriptions");
            e.HasKey(x => x.TenantId);
            e.HasIndex(x => x.PlanId);
        });
    }
}
