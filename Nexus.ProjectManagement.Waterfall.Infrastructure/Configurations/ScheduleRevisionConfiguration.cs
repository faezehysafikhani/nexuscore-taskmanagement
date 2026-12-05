using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nexus.ProjectManagement.Waterfall.Domain;

namespace Nexus.ProjectManagement.Waterfall.Infrastructure.Configurations;

public sealed class ScheduleRevisionConfiguration : IEntityTypeConfiguration<ScheduleRevision>
{
    public void Configure(EntityTypeBuilder<ScheduleRevision> builder)
    {
        builder.ToTable("ScheduleRevisions", "waterfall");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.BaseVersion).HasMaxLength(64);
        builder.Property(x => x.PayloadJson);
        builder.Property(x => x.DecisionComment).HasMaxLength(2000);

        // The lock asks "is there one with the approvers" on every change to a schedule: project + status finds it without reading the payloads.
        builder.HasIndex(x => new { x.ProjectId, x.Status });
    }
}
