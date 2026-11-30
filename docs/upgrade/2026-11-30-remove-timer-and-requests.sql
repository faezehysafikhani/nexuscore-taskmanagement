-- The timer and the task requests were removed from the product (commercial edition).
-- The timer's table goes; time already logged (task_management.TimeEntries) is untouched.
IF OBJECT_ID(N'[task_management].[RunningTimers]') IS NOT NULL DROP TABLE [task_management].[RunningTimers];

-- Old request tables (task_management.TaskRequests, task_management.RequestCategories) are deliberately LEFT as they are:
-- the application no longer reads or writes them. Drop them yourself once nobody needs their history:
--   DROP TABLE [task_management].[TaskRequests];
--   DROP TABLE [task_management].[RequestCategories];
