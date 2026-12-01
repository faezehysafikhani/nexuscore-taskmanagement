/*
    Upgrade an EXISTING NexusCore database: a delay reason can name the schedule activity or task it
    concerns. Adds one nullable column, [progress].[DelayReasons].[ActivityId] (no foreign key: the
    progress module does not depend on the schedule modules). Existing rows keep NULL. Safe to run more than once.
    Apply this BEFORE deploying the build that contains ActivityId.

        sqlcmd -S <server> -d <database> -E -C -b -i 2026-12-01-add-delay-reason-activity.sql
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

IF OBJECT_ID(N'[progress].[DelayReasons]', N'U') IS NULL
BEGIN
    PRINT N'Skipped: [progress].[DelayReasons] does not exist. Nothing to upgrade.';
    SET NOEXEC ON;
END
GO

BEGIN TRANSACTION;

IF COL_LENGTH(N'[progress].[DelayReasons]', N'ActivityId') IS NULL
    ALTER TABLE [progress].[DelayReasons] ADD [ActivityId] uniqueidentifier NULL;

COMMIT TRANSACTION;
GO

SET NOEXEC OFF;
GO
