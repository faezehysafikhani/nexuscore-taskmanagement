using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Nexus.Integrations.CommercialWork;

/// <summary>
/// Creates the commercial edition's tables when the host starts: idempotent, additive, and only for the features the host
/// runs. Registered only by the commercial host, so no other host ever creates them.
/// </summary>
public static class CommercialWorkSchema
{
    public const string ExtensionsSql = """
        IF SCHEMA_ID(N'commercial_work') IS NULL EXEC(N'CREATE SCHEMA [commercial_work]');
        IF OBJECT_ID(N'[commercial_work].[DeadlineExtensionRequests]') IS NULL
        BEGIN
            CREATE TABLE [commercial_work].[DeadlineExtensionRequests] (
                [Id] uniqueidentifier NOT NULL,
                [TenantId] uniqueidentifier NOT NULL,
                [TaskId] uniqueidentifier NOT NULL,
                [RequestedByUserId] uniqueidentifier NOT NULL,
                [CurrentDueDate] date NOT NULL,
                [RequestedDueDate] date NOT NULL,
                [Reason] nvarchar(1000) NOT NULL,
                [Status] int NOT NULL,
                [DecidedByUserId] uniqueidentifier NULL,
                [ApprovedDueDate] date NULL,
                [DecisionNote] nvarchar(1000) NULL,
                [CreatedAtUtc] datetimeoffset NOT NULL,
                [DecidedAtUtc] datetimeoffset NULL,
                CONSTRAINT [PK_DeadlineExtensionRequests] PRIMARY KEY ([Id]));
            CREATE INDEX [IX_DeadlineExtensionRequests_TenantId_TaskId] ON [commercial_work].[DeadlineExtensionRequests] ([TenantId], [TaskId]);
            CREATE INDEX [IX_DeadlineExtensionRequests_TenantId_RequestedByUserId] ON [commercial_work].[DeadlineExtensionRequests] ([TenantId], [RequestedByUserId]);
            -- At most one open request per task, whatever the code does.
            CREATE UNIQUE INDEX [UX_DeadlineExtensionRequests_OnePendingPerTask] ON [commercial_work].[DeadlineExtensionRequests] ([TaskId]) WHERE [Status] = 0;
        END
        """;

    public const string OkrSql = """
        IF SCHEMA_ID(N'commercial_work') IS NULL EXEC(N'CREATE SCHEMA [commercial_work]');
        IF OBJECT_ID(N'[commercial_work].[Objectives]') IS NULL
        BEGIN
            CREATE TABLE [commercial_work].[Objectives] (
                [Id] uniqueidentifier NOT NULL,
                [TenantId] uniqueidentifier NOT NULL,
                [Title] nvarchar(300) NOT NULL,
                [Description] nvarchar(2000) NULL,
                [OwnerUserId] uniqueidentifier NOT NULL,
                [CreatedByUserId] uniqueidentifier NOT NULL,
                [StartDate] date NOT NULL,
                [EndDate] date NOT NULL,
                [Status] int NOT NULL,
                [CreatedAtUtc] datetimeoffset NOT NULL,
                CONSTRAINT [PK_Objectives] PRIMARY KEY ([Id]));
            CREATE INDEX [IX_Objectives_TenantId_Status] ON [commercial_work].[Objectives] ([TenantId], [Status]);
        END
        IF OBJECT_ID(N'[commercial_work].[KeyResults]') IS NULL
        BEGIN
            CREATE TABLE [commercial_work].[KeyResults] (
                [Id] uniqueidentifier NOT NULL,
                [TenantId] uniqueidentifier NOT NULL,
                [ObjectiveId] uniqueidentifier NOT NULL,
                [Title] nvarchar(300) NOT NULL,
                [Kind] int NOT NULL,
                [StartValue] float NOT NULL,
                [TargetValue] float NOT NULL,
                [CurrentValue] float NOT NULL,
                [Unit] nvarchar(30) NULL,
                [CreatedAtUtc] datetimeoffset NOT NULL,
                CONSTRAINT [PK_KeyResults] PRIMARY KEY ([Id]));
            CREATE INDEX [IX_KeyResults_ObjectiveId] ON [commercial_work].[KeyResults] ([ObjectiveId]);
        END
        IF OBJECT_ID(N'[commercial_work].[KeyResultTasks]') IS NULL
        BEGIN
            CREATE TABLE [commercial_work].[KeyResultTasks] (
                [KeyResultId] uniqueidentifier NOT NULL,
                [TaskId] uniqueidentifier NOT NULL,
                [TenantId] uniqueidentifier NOT NULL,
                CONSTRAINT [PK_KeyResultTasks] PRIMARY KEY ([KeyResultId], [TaskId]));
            CREATE INDEX [IX_KeyResultTasks_TaskId] ON [commercial_work].[KeyResultTasks] ([TaskId]);
        END
        IF OBJECT_ID(N'[commercial_work].[KeyResultCheckIns]') IS NULL
        BEGIN
            CREATE TABLE [commercial_work].[KeyResultCheckIns] (
                [Id] uniqueidentifier NOT NULL,
                [TenantId] uniqueidentifier NOT NULL,
                [KeyResultId] uniqueidentifier NOT NULL,
                [Value] float NOT NULL,
                [Note] nvarchar(1000) NULL,
                [UserId] uniqueidentifier NOT NULL,
                [AtUtc] datetimeoffset NOT NULL,
                CONSTRAINT [PK_KeyResultCheckIns] PRIMARY KEY ([Id]));
            CREATE INDEX [IX_KeyResultCheckIns_KeyResultId] ON [commercial_work].[KeyResultCheckIns] ([KeyResultId]);
        END
        """;

    public const string PoolSql = """
        IF SCHEMA_ID(N'commercial_work') IS NULL EXEC(N'CREATE SCHEMA [commercial_work]');
        IF OBJECT_ID(N'[commercial_work].[PoolTasks]') IS NULL
        BEGIN
            CREATE TABLE [commercial_work].[PoolTasks] (
                [TaskId] uniqueidentifier NOT NULL,
                [TenantId] uniqueidentifier NOT NULL,
                [PostedByUserId] uniqueidentifier NOT NULL,
                [PostedAtUtc] datetimeoffset NOT NULL,
                [ClaimedByUserId] uniqueidentifier NULL,
                [ClaimedAtUtc] datetimeoffset NULL,
                CONSTRAINT [PK_PoolTasks] PRIMARY KEY ([TaskId]));
            CREATE INDEX [IX_PoolTasks_TenantId_ClaimedByUserId] ON [commercial_work].[PoolTasks] ([TenantId], [ClaimedByUserId]);
        END
        """;
}

public sealed class CommercialWorkSchemaPatcher(IServiceScopeFactory scopes, ILogger<CommercialWorkSchemaPatcher> logger, IReadOnlyList<(string Name, string Sql)> steps) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CommercialWorkDbContext>();
        if (!db.Database.IsSqlServer())
        {
            return;
        }

        foreach (var (name, sql) in steps)
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(sql, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Commercial work schema step {Step} failed; the features that need it will not work until the database is fixed.", name);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
