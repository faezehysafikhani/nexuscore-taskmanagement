-- A task can be split into several tasks (تقسیم کار): the split task keeps SplitAtUtc, each part keeps the task it came from.
-- The same idempotent statements the module runs on start-up (TaskManagementSchema.AddTaskSplitSql) and its migration.
IF OBJECT_ID(N'[task_management].[Tasks]') IS NOT NULL
BEGIN
    IF COL_LENGTH(N'task_management.Tasks', N'SplitAtUtc') IS NULL ALTER TABLE [task_management].[Tasks] ADD [SplitAtUtc] datetimeoffset NULL;
    IF COL_LENGTH(N'task_management.Tasks', N'SplitFromTaskId') IS NULL ALTER TABLE [task_management].[Tasks] ADD [SplitFromTaskId] uniqueidentifier NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Tasks_SplitFromTaskId' AND object_id = OBJECT_ID(N'[task_management].[Tasks]'))
        EXEC(N'CREATE INDEX [IX_Tasks_SplitFromTaskId] ON [task_management].[Tasks] ([SplitFromTaskId]) WHERE [SplitFromTaskId] IS NOT NULL');
END
