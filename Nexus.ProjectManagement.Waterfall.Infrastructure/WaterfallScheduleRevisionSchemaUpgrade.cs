using Microsoft.EntityFrameworkCore;

namespace Nexus.ProjectManagement.Waterfall.Infrastructure;

/// <summary>
/// Brings an existing deployment's waterfall schema up to the current model for schedule proposals: the table that keeps each save of a
/// project's schedule (the change set, who sent it, where it stands) and the index the schedule's lock asks. ModuleSchemaInitializer
/// never adds a table to a schema that exists, so it is patched in; a no-op once it exists. Hosts that manage the schema by script apply
/// docs/upgrade/2026-12-05-add-schedule-revisions.sql, which does the same thing.
/// </summary>
public static class WaterfallScheduleRevisionSchemaUpgrade
{
    // Kept identical to the DDL EF generates for the model; a test compares them.
    internal static readonly string[] Statements =
    [
        """
        IF OBJECT_ID(N'[waterfall].[ScheduleRevisions]', N'U') IS NULL
            CREATE TABLE [waterfall].[ScheduleRevisions] (
                [Id] uniqueidentifier NOT NULL,
                [TenantId] uniqueidentifier NOT NULL,
                [ProjectId] uniqueidentifier NOT NULL,
                [SubmittedByUserId] uniqueidentifier NULL,
                [BaseVersion] nvarchar(64) NOT NULL,
                [PayloadJson] nvarchar(max) NOT NULL,
                [AddedCount] int NOT NULL,
                [ChangedCount] int NOT NULL,
                [RemovedCount] int NOT NULL,
                [Status] int NOT NULL,
                [DecisionComment] nvarchar(2000) NULL,
                [DecidedAtUtc] datetimeoffset NULL,
                [CreatedAtUtc] datetimeoffset NOT NULL,
                [CreatedByUserId] uniqueidentifier NULL,
                [ModifiedAtUtc] datetimeoffset NULL,
                [ModifiedByUserId] uniqueidentifier NULL,
                CONSTRAINT [PK_ScheduleRevisions] PRIMARY KEY ([Id])
            );
        """,

        """
        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ScheduleRevisions_ProjectId_Status' AND object_id = OBJECT_ID(N'[waterfall].[ScheduleRevisions]'))
            CREATE INDEX [IX_ScheduleRevisions_ProjectId_Status] ON [waterfall].[ScheduleRevisions] ([ProjectId], [Status]);
        """
    ];

    public static async Task EnsureCurrentAsync(DbContext waterfallDbContext, CancellationToken cancellationToken)
    {
        await using var transaction = await waterfallDbContext.Database.BeginTransactionAsync(cancellationToken);
        foreach (var statement in Statements)
        {
            await waterfallDbContext.Database.ExecuteSqlRawAsync(statement, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }
}
