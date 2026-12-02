using Microsoft.EntityFrameworkCore;

namespace Nexus.ProjectManagement.Core.Infrastructure;

/// <summary>
/// Brings an existing deployment's project table up to the current model for the management dashboard: an index on
/// (TenantId, Status, ApprovalStatus), which lets the database count a tenant's projects by status from the index alone (the dashboard
/// cards and chart) instead of reading every project row. ModuleSchemaInitializer.EnsureCreatedAsync never adds an index to a table
/// that already exists, so it is patched in. A host that runs EnsureCreatedAsync for this module can call this right after it on every
/// start; it is a no-op once the index exists. Hosts that manage the schema by script apply docs/upgrade/2026-12-02-add-dashboard-indexes.sql.
/// </summary>
public static class ProjectDashboardIndexSchemaUpgrade
{
    // Kept identical to the index EF declares for the model; a test compares them.
    internal static readonly string[] Statements =
    [
        """
        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Projects_TenantId_Status_ApprovalStatus' AND object_id = OBJECT_ID(N'project_management.Projects'))
            CREATE INDEX [IX_Projects_TenantId_Status_ApprovalStatus] ON [project_management].[Projects] ([TenantId], [Status], [ApprovalStatus]);
        """
    ];

    public static async Task EnsureCurrentAsync(DbContext dbContext, CancellationToken cancellationToken)
    {
        foreach (var statement in Statements)
        {
            await dbContext.Database.ExecuteSqlRawAsync(statement, cancellationToken);
        }
    }
}
