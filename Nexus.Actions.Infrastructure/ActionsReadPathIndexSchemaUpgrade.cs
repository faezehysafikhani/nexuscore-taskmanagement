using Microsoft.EntityFrameworkCore;

namespace Nexus.Actions.Infrastructure;

/// <summary>
/// Brings an existing deployment's actions table up to the current model for the read paths that run on every page load: the task centre's
/// number (a user's own open or overdue actions, from an index on the responsible user) and the dashboard's day panel (actions running on
/// a day, from a covering index on the dates). ModuleSchemaInitializer.EnsureCreatedAsync never adds an index to a table that already
/// exists, so they are patched in; a no-op once they exist. Hosts that manage the schema by script apply
/// docs/upgrade/2026-12-03-add-read-path-indexes.sql.
/// </summary>
public static class ActionsReadPathIndexSchemaUpgrade
{
    // Kept identical to the indexes EF declares for the model; a test compares them.
    internal static readonly string[] Statements =
    [
        """
        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Actions_TenantId_ResponsibleUserId' AND object_id = OBJECT_ID(N'actions.Actions'))
            CREATE INDEX [IX_Actions_TenantId_ResponsibleUserId] ON [actions].[Actions] ([TenantId], [ResponsibleUserId]) INCLUDE ([Status], [EndDate]);
        """,
        """
        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Actions_TenantId_StartDate_EndDate' AND object_id = OBJECT_ID(N'actions.Actions'))
            CREATE INDEX [IX_Actions_TenantId_StartDate_EndDate] ON [actions].[Actions] ([TenantId], [StartDate], [EndDate]) INCLUDE ([Title], [Status], [CreatedAtUtc]);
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
