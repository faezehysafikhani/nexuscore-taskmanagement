/*
    Upgrade an EXISTING NexusCore database for the read paths that run on every page load. Three covering indexes:

      [IX_Actions_TenantId_ResponsibleUserId]   the task centre's number: a user's own open or overdue actions
      [IX_Actions_TenantId_StartDate_EndDate]   the dashboard's day panel: actions running on a day
      [IX_Projects_TenantId_StartDate_EndDate]  the dashboard's day panel and the portfolio's overdue number

    Measured on 10,000 projects / 27,000 actions (SET STATISTICS IO, logical reads per statement):
      a user's due actions              2251 -> 8
      actions running on a day (count)  2251 -> 212
      projects running on a day (count)  946 -> 85
      overdue projects (count)           946 -> 126
    Sizes: about 1.6 MB, 2.6 MB and 1.0 MB at that volume; they add a little work to every insert and update of an action or project.
    No data changes. Safe to run more than once; creating an index on a very large table takes a moment.

        sqlcmd -S <server> -d <database> -E -C -b -i 2026-12-03-add-read-path-indexes.sql
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

IF OBJECT_ID(N'[actions].[Actions]', N'U') IS NULL
    PRINT N'Skipped: [actions].[Actions] does not exist.';
ELSE IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Actions_TenantId_ResponsibleUserId' AND object_id = OBJECT_ID(N'actions.Actions'))
    CREATE INDEX [IX_Actions_TenantId_ResponsibleUserId] ON [actions].[Actions] ([TenantId], [ResponsibleUserId]) INCLUDE ([Status], [EndDate]);
GO

IF OBJECT_ID(N'[actions].[Actions]', N'U') IS NULL
    PRINT N'Skipped: [actions].[Actions] does not exist.';
ELSE IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Actions_TenantId_StartDate_EndDate' AND object_id = OBJECT_ID(N'actions.Actions'))
    CREATE INDEX [IX_Actions_TenantId_StartDate_EndDate] ON [actions].[Actions] ([TenantId], [StartDate], [EndDate]) INCLUDE ([Title], [Status], [CreatedAtUtc]);
GO

IF OBJECT_ID(N'[project_management].[Projects]', N'U') IS NULL
    PRINT N'Skipped: [project_management].[Projects] does not exist.';
ELSE IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Projects_TenantId_StartDate_EndDate' AND object_id = OBJECT_ID(N'project_management.Projects'))
    CREATE INDEX [IX_Projects_TenantId_StartDate_EndDate] ON [project_management].[Projects] ([TenantId], [StartDate], [EndDate]) INCLUDE ([Name], [Status], [ApprovalStatus], [CreatedAtUtc]);
GO
