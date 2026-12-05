/*
    Upgrade an EXISTING NexusCore database for schedule proposals (a project's schedule saved as one change set).

    Adds [waterfall].[ScheduleRevisions]: each save of a waterfall project's schedule - who sent it, the change set (what was added,
    changed and removed, as JSON), and where it stands (with the approvers, applied, refused, or approved but not applicable) - and the
    index [IX_ScheduleRevisions_ProjectId_Status] the schedule's lock asks on every change to a schedule.

    Additive only: no existing table or row is touched. Safe to run more than once.

        sqlcmd -S <server> -d <database> -E -C -b -i 2026-12-05-add-schedule-revisions.sql

    Roll back (loses the saved change sets and any proposal still with the approvers; back up first):

        DROP TABLE [waterfall].[ScheduleRevisions];
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

IF SCHEMA_ID(N'waterfall') IS NULL
BEGIN
    PRINT N'Skipped: the waterfall schema does not exist (Waterfall is not installed in this database).';
    SET NOEXEC ON;
END
GO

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
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ScheduleRevisions_ProjectId_Status' AND object_id = OBJECT_ID(N'[waterfall].[ScheduleRevisions]'))
    CREATE INDEX [IX_ScheduleRevisions_ProjectId_Status] ON [waterfall].[ScheduleRevisions] ([ProjectId], [Status]);
GO

SET NOEXEC OFF;
GO
