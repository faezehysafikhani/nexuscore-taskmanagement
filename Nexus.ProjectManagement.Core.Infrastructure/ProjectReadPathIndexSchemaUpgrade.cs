using Microsoft.EntityFrameworkCore;

namespace Nexus.ProjectManagement.Core.Infrastructure;

/// <summary>
/// Brings an existing deployment's projects table up to the current model for the dashboard's day panel and the portfolio's overdue
/// number: a covering index on (TenantId, StartDate, EndDate). ModuleSchemaInitializer.EnsureCreatedAsync never adds an index to a table
/// that already exists, so it is patched in; a no-op once it exists. Hosts that manage the schema by script apply
/// docs/upgrade/2026-12-03-add-read-path-indexes.sql.
/// </summary>
public static class ProjectReadPathIndexSchemaUpgrade
{
    // Kept identical to the index EF declares for the model; a test compares them.
    internal static readonly string[] Statements =
    [
        """
        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Projects_TenantId_StartDate_EndDate' AND object_id = OBJECT_ID(N'project_management.Projects'))
            CREATE INDEX [IX_Projects_TenantId_StartDate_EndDate] ON [project_management].[Projects] ([TenantId], [StartDate], [EndDate]) INCLUDE ([Name], [Status], [ApprovalStatus], [CreatedAtUtc]);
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
