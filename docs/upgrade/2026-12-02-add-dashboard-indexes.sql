/*
    Upgrade an EXISTING NexusCore database for the management dashboard: two indexes that let the database count
    projects by (status, approval status) and actions by status from the index alone, instead of reading every row.
    Adds [IX_Projects_TenantId_Status_ApprovalStatus] on [project_management].[Projects] and [IX_Actions_TenantId_Status] on
    [actions].[Actions]. No data changes. Safe to run more than once; creating an index on a very large table takes a moment.

        sqlcmd -S <server> -d <database> -E -C -b -i 2026-12-02-add-dashboard-indexes.sql
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

IF OBJECT_ID(N'[project_management].[Projects]', N'U') IS NULL
    PRINT N'Skipped: [project_management].[Projects] does not exist.';
ELSE IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Projects_TenantId_Status_ApprovalStatus' AND object_id = OBJECT_ID(N'project_management.Projects'))
    CREATE INDEX [IX_Projects_TenantId_Status_ApprovalStatus] ON [project_management].[Projects] ([TenantId], [Status], [ApprovalStatus]);
GO

IF OBJECT_ID(N'[actions].[Actions]', N'U') IS NULL
    PRINT N'Skipped: [actions].[Actions] does not exist.';
ELSE IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Actions_TenantId_Status' AND object_id = OBJECT_ID(N'actions.Actions'))
    CREATE INDEX [IX_Actions_TenantId_Status] ON [actions].[Actions] ([TenantId], [Status]);
GO
