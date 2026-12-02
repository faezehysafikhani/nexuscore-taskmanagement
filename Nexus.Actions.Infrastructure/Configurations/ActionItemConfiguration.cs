using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nexus.Actions.Domain;

namespace Nexus.Actions.Infrastructure.Configurations;

public sealed class ActionItemConfiguration : IEntityTypeConfiguration<ActionItem>
{
    public void Configure(EntityTypeBuilder<ActionItem> builder)
    {
        builder.ToTable("Actions", "actions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Title).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(2000);
        builder.Property(x => x.SourceType).HasMaxLength(40);
        builder.Property(x => x.RecurrenceDurationHours).HasPrecision(5, 2);

        builder.HasIndex(x => x.TenantId);
        builder.HasIndex(x => x.ProjectId);
        // The dashboard counts actions by status: this index answers it without reading the action rows.
        builder.HasIndex(x => new { x.TenantId, x.Status });
        // The task centre's number (a user's own open or overdue actions) and the dashboard's day panel read these two without
        // touching the table rows: see docs/upgrade/2026-12-03-add-read-path-indexes.sql for the measured effect.
        builder.HasIndex(x => new { x.TenantId, x.ResponsibleUserId }).IncludeProperties(x => new { x.Status, x.EndDate });
        builder.HasIndex(x => new { x.TenantId, x.StartDate, x.EndDate }).IncludeProperties(x => new { x.Title, x.Status, x.CreatedAtUtc });
    }
}
