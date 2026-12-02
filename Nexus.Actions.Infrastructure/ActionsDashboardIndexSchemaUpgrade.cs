using Microsoft.EntityFrameworkCore;

namespace Nexus.Actions.Infrastructure;

/// <summary>
/// Brings an existing deployment's actions table up to the current model for the management dashboard: an index on (TenantId, Status),
/// which lets the database count a tenant's actions by status from the index alone (the dashboard cards) instead of reading every action
/// row. ModuleSchemaInitializer.EnsureCreatedAsync never adds an index to a table that already exists, so it is patched in; a no-op once
/// the index exists. Hosts that manage the schema by script apply docs/upgrade/2026-12-02-add-dashboard-indexes.sql.
/// </summary>
public static class ActionsDashboardIndexSchemaUpgrade
{
    // Kept identical to the index EF declares for the model; a test compares them.
    internal static readonly string[] Statements =
    [
        """
        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Actions_TenantId_Status' AND object_id = OBJECT_ID(N'actions.Actions'))
            CREATE INDEX [IX_Actions_TenantId_Status] ON [actions].[Actions] ([TenantId], [Status]);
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
