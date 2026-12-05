using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NexusCore.Application.Editions;

namespace Nexus.Integrations.Plans;

/// <summary>Creates the plans' tables and the first plans when the host starts: idempotent, additive, only on the commercial host.</summary>
public static class PlansSchema
{
    public const string Sql = """
        IF SCHEMA_ID(N'plans') IS NULL EXEC(N'CREATE SCHEMA [plans]');
        IF OBJECT_ID(N'[plans].[Plans]') IS NULL
        BEGIN
            CREATE TABLE [plans].[Plans] (
                [Id] uniqueidentifier NOT NULL,
                [Code] nvarchar(50) NOT NULL,
                [Name] nvarchar(100) NOT NULL,
                [Description] nvarchar(500) NULL,
                [MonthlyPrice] decimal(18,0) NOT NULL,
                [YearlyPrice] decimal(18,0) NOT NULL,
                [MaxUsers] int NULL,
                [MaxStorageMb] int NULL,
                [FeaturesCsv] nvarchar(1000) NOT NULL,
                [IsActive] bit NOT NULL,
                [IsPublic] bit NOT NULL,
                [SortOrder] int NOT NULL,
                CONSTRAINT [PK_Plans] PRIMARY KEY ([Id]));
            CREATE UNIQUE INDEX [IX_Plans_Code] ON [plans].[Plans] ([Code]);
        END
        IF OBJECT_ID(N'[plans].[Subscriptions]') IS NULL
        BEGIN
            CREATE TABLE [plans].[Subscriptions] (
                [TenantId] uniqueidentifier NOT NULL,
                [PlanId] uniqueidentifier NOT NULL,
                [StartsOn] date NOT NULL,
                [ValidUntil] date NULL,
                [IsTrial] bit NOT NULL,
                [TrialUsedOn] date NULL,
                [UpdatedAtUtc] datetimeoffset NOT NULL,
                CONSTRAINT [PK_Subscriptions] PRIMARY KEY ([TenantId]));
            CREATE INDEX [IX_Subscriptions_PlanId] ON [plans].[Subscriptions] ([PlanId]);
        END
        IF OBJECT_ID(N'[plans].[Orders]') IS NULL
        BEGIN
            CREATE TABLE [plans].[Orders] (
                [Id] uniqueidentifier NOT NULL,
                [TenantId] uniqueidentifier NOT NULL,
                [PlanId] uniqueidentifier NOT NULL,
                [PlanCode] nvarchar(50) NOT NULL,
                [PlanName] nvarchar(100) NOT NULL,
                [Months] int NOT NULL,
                [Subtotal] decimal(18,0) NOT NULL,
                [TaxPercent] decimal(5,2) NOT NULL,
                [Tax] decimal(18,0) NOT NULL,
                [Total] decimal(18,0) NOT NULL,
                [Reference] nvarchar(300) NULL,
                [Status] int NOT NULL,
                [RequestedByUserId] uniqueidentifier NOT NULL,
                [CreatedAtUtc] datetimeoffset NOT NULL,
                [DecidedByUserId] uniqueidentifier NULL,
                [DecidedAtUtc] datetimeoffset NULL,
                [DecisionNote] nvarchar(500) NULL,
                CONSTRAINT [PK_Orders] PRIMARY KEY ([Id]));
            CREATE INDEX [IX_Orders_TenantId_Status] ON [plans].[Orders] ([TenantId], [Status]);
            -- One open order per organization, whatever the code does.
            CREATE UNIQUE INDEX [UX_Orders_OnePendingPerTenant] ON [plans].[Orders] ([TenantId]) WHERE [Status] = 0;
        END
        IF OBJECT_ID(N'[plans].[Payments]') IS NULL
        BEGIN
            CREATE TABLE [plans].[Payments] (
                [Id] uniqueidentifier NOT NULL,
                [OrderId] uniqueidentifier NOT NULL,
                [TenantId] uniqueidentifier NOT NULL,
                [Amount] decimal(18,0) NOT NULL,
                [Gateway] nvarchar(30) NOT NULL,
                [Status] int NOT NULL,
                [StartedByUserId] uniqueidentifier NOT NULL,
                [CreatedAtUtc] datetimeoffset NOT NULL,
                [CompletedAtUtc] datetimeoffset NULL,
                CONSTRAINT [PK_Payments] PRIMARY KEY ([Id]));
            CREATE INDEX [IX_Payments_OrderId] ON [plans].[Payments] ([OrderId]);
        END
        IF OBJECT_ID(N'[plans].[Invoices]') IS NULL
        BEGIN
            CREATE TABLE [plans].[Invoices] (
                [Id] uniqueidentifier NOT NULL,
                [Number] nvarchar(30) NOT NULL,
                [OrderId] uniqueidentifier NOT NULL,
                [TenantId] uniqueidentifier NOT NULL,
                [PlanName] nvarchar(100) NOT NULL,
                [Months] int NOT NULL,
                [PeriodStart] date NOT NULL,
                [PeriodEnd] date NOT NULL,
                [Subtotal] decimal(18,0) NOT NULL,
                [TaxPercent] decimal(5,2) NOT NULL,
                [Tax] decimal(18,0) NOT NULL,
                [Total] decimal(18,0) NOT NULL,
                [PaidBy] nvarchar(20) NOT NULL,
                [IssuedAtUtc] datetimeoffset NOT NULL,
                CONSTRAINT [PK_Invoices] PRIMARY KEY ([Id]));
            CREATE UNIQUE INDEX [UX_Invoices_OrderId] ON [plans].[Invoices] ([OrderId]);
            CREATE UNIQUE INDEX [UX_Invoices_Number] ON [plans].[Invoices] ([Number]);
            CREATE INDEX [IX_Invoices_TenantId] ON [plans].[Invoices] ([TenantId]);
        END
        IF OBJECT_ID(N'[plans].[Leads]') IS NULL
        BEGIN
            CREATE TABLE [plans].[Leads] (
                [Id] uniqueidentifier NOT NULL,
                [Organization] nvarchar(150) NOT NULL,
                [ContactName] nvarchar(100) NOT NULL,
                [Phone] nvarchar(30) NOT NULL,
                [Email] nvarchar(150) NULL,
                [PlanCode] nvarchar(50) NULL,
                [WantsTrial] bit NOT NULL,
                [Note] nvarchar(500) NULL,
                [CreatedAtUtc] datetimeoffset NOT NULL,
                [Handled] bit NOT NULL,
                CONSTRAINT [PK_Leads] PRIMARY KEY ([Id]));
            CREATE INDEX [IX_Leads_Handled] ON [plans].[Leads] ([Handled]);
        END
        -- Phase 4: the credit of a plan change (additive, for tables made before it).
        IF COL_LENGTH(N'plans.Orders', N'Credit') IS NULL ALTER TABLE [plans].[Orders] ADD [Credit] decimal(18,0) NOT NULL CONSTRAINT [DF_Orders_Credit] DEFAULT 0;
        IF COL_LENGTH(N'plans.Invoices', N'Credit') IS NULL ALTER TABLE [plans].[Invoices] ADD [Credit] decimal(18,0) NOT NULL CONSTRAINT [DF_Invoices_Credit] DEFAULT 0;
        """;

    public const string TrialCode = "trial";

    /// <summary>The plans a fresh installation starts with (test prices, in tomans; an admin edits them).</summary>
    public static IReadOnlyList<Plan> DefaultPlans() =>
    [
        new() { Id = Guid.Parse("7f1c0001-0000-4000-8000-000000000001"), Code = "basic", Name = "پایه", SortOrder = 1,
            Description = "برای شرکت‌های کوچک: بورد، فهرست، گزارش‌ها و کارهای روزمره.",
            MonthlyPrice = 490_000, YearlyPrice = 4_900_000, MaxUsers = 15, MaxStorageMb = 5 * 1024, FeaturesCsv = string.Empty },
        new() { Id = Guid.Parse("7f1c0001-0000-4000-8000-000000000002"), Code = "professional", Name = "حرفه‌ای", SortOrder = 2,
            Description = "برای سازمان‌های متوسط: گانت، تمدید مهلت، استخر فعالیت و نمای مدیر.",
            MonthlyPrice = 1_900_000, YearlyPrice = 19_000_000, MaxUsers = 100, MaxStorageMb = 50 * 1024, FeaturesCsv = PlanFeatures.Join(PlanFeatures.Professional) },
        new() { Id = Guid.Parse("7f1c0001-0000-4000-8000-000000000003"), Code = "enterprise", Name = "سازمانی", SortOrder = 3,
            Description = "برای سازمان‌های بزرگ: همه‌ی قابلیت‌ها، بدون سقف کاربر و فضا.",
            MonthlyPrice = 7_900_000, YearlyPrice = 79_000_000, MaxUsers = null, MaxStorageMb = null, FeaturesCsv = PlanFeatures.Join(PlanFeatures.Sellable) },
        new() { Id = Guid.Parse("7f1c0001-0000-4000-8000-000000000004"), Code = TrialCode, Name = "آزمایشی ۱۴ روزه", SortOrder = 99, IsPublic = false,
            Description = "همه‌ی قابلیت‌ها برای ۱۴ روز.",
            MonthlyPrice = 0, YearlyPrice = 0, MaxUsers = 50, MaxStorageMb = 10 * 1024, FeaturesCsv = PlanFeatures.Join(PlanFeatures.Sellable) },
    ];
}

public sealed class PlansSchemaPatcher(IServiceScopeFactory scopes, ILogger<PlansSchemaPatcher> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlansDbContext>();
        if (!db.Database.IsSqlServer())
        {
            return;
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(PlansSchema.Sql, cancellationToken);
            await SeedAsync(db, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Creating the plans' tables failed; plans will not work until the database is fixed.");
        }
    }

    /// <summary>Adds the starting plans that are not there yet (by code); plans an admin changed or removed are left alone once any exists.</summary>
    public static async Task SeedAsync(PlansDbContext db, CancellationToken cancellationToken)
    {
        if (await db.Plans.AnyAsync(cancellationToken))
        {
            return;
        }

        db.Plans.AddRange(PlansSchema.DefaultPlans());
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
