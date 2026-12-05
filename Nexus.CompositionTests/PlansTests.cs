using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Nexus.Integrations.Plans;
using NexusCore.Application.Editions;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;
using System.Security.Claims;

namespace Nexus.CompositionTests;

/// <summary>Plans and subscriptions: what a plan gives an organization, the gate, the grace days and read-only, and the trial.</summary>
public sealed class PlansTests : IDisposable
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 12, 5);

    private sealed class Clock(DateOnly day) : TimeProvider
    {
        public DateOnly Day { get; set; } = day;
        public override DateTimeOffset GetUtcNow() => new(Day.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero);
    }

    private sealed class Membership : ITenantMembershipGateway
    {
        public int Users = 3;
        public long Bytes;
        public readonly List<(Guid Tenant, string Plan, int? MaxUsers, int? MaxMb, DateOnly From, DateOnly? Until)> Sets = [];
        public Task<(int ActiveUsers, long StorageBytes)> UsageAsync(Guid tenantId, CancellationToken ct) => Task.FromResult((Users, Bytes));
        public Task SetAsync(Guid tenantId, string planName, int? maxUsers, int? maxStorageMb, DateOnly validFrom, DateOnly? validUntil, string notes, CancellationToken ct)
        {
            Sets.Add((tenantId, planName, maxUsers, maxStorageMb, validFrom, validUntil));
            return Task.CompletedTask;
        }
        public Task<IReadOnlyDictionary<Guid, string>> NamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(userIds.ToDictionary(id => id, _ => "کاربر"));
    }

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly PlansDbContext _db;
    private readonly Membership _membership = new();
    private readonly Clock _clock = new(Day);
    private readonly PlanStateStore _store;
    private readonly PlanService _service;

    public PlansTests()
    {
        _connection.Open();
        _db = new PlansDbContext(new DbContextOptionsBuilder<PlansDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
        PlansSchemaPatcher.SeedAsync(_db, default).GetAwaiter().GetResult();
        var services = new ServiceCollection();
        services.AddScoped(_ => new PlansDbContext(new DbContextOptionsBuilder<PlansDbContext>().UseSqlite(_connection).Options));
        _store = new PlanStateStore(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), _clock, NullLogger<PlanStateStore>.Instance);
        _service = new PlanService(_db, _membership, _store, _clock, new ConfigurationBuilder().Build());
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private static Plan PlanOf(string features, string code = "x") => new() { Id = Guid.NewGuid(), Code = code, Name = code, FeaturesCsv = features };

    // ---- the pure rules

    [Fact]
    public void NoSubscription_IsLegacy_AndKeepsEveryFeature()
    {
        var state = PlanAccess.Compute(null, null, Day);
        Assert.Equal(PlanStatus.Legacy, state.Status);
        Assert.All(PlanFeatures.Sellable, f => Assert.True(PlanAccess.Allows(state, f)));
    }

    [Fact]
    public void APlanGivesItsFeatures_AndNeverDecidesTheFeaturesItDoesNotSell()
    {
        var plan = PlanOf(CommercialFeature.TaskPool);
        var state = PlanAccess.Compute(new Subscription { TenantId = Tenant, PlanId = plan.Id, StartsOn = Day, ValidUntil = Day.AddDays(30) }, plan, Day);
        Assert.Equal(PlanStatus.Active, state.Status);
        Assert.True(PlanAccess.Allows(state, CommercialFeature.TaskPool));
        Assert.False(PlanAccess.Allows(state, CommercialFeature.Okr));
        Assert.True(PlanAccess.Allows(state, CommercialFeature.Mfa)); // identity security is not sold in plans
        Assert.True(PlanAccess.Allows(state, CommercialFeature.Plans));
    }

    [Theory]
    [InlineData(0, PlanStatus.Active)]
    [InlineData(1, PlanStatus.Grace)]
    [InlineData(7, PlanStatus.Grace)]
    [InlineData(8, PlanStatus.ReadOnly)]
    public void AfterTheEnd_SevenGraceDaysThenReadOnly(int daysPastTheLastPaidDay, PlanStatus expected)
    {
        var plan = PlanOf(CommercialFeature.TaskPool);
        var sub = new Subscription { TenantId = Tenant, PlanId = plan.Id, StartsOn = Day.AddDays(-60), ValidUntil = Day.AddDays(-daysPastTheLastPaidDay) };
        var state = PlanAccess.Compute(sub, plan, Day);
        Assert.Equal(expected, state.Status);
        // Grace keeps the features; read-only takes the sold ones away.
        Assert.Equal(expected != PlanStatus.ReadOnly, PlanAccess.Allows(state, CommercialFeature.TaskPool));
    }

    [Fact]
    public void RoutesBelongToTheirFeature_AndReadOnlyBlocksWorkWritesOnly()
    {
        Assert.Equal(CommercialFeature.TeamCapacity, PlanRoutes.FeatureFor("/api/team-capacity"));
        Assert.Equal(CommercialFeature.Okr, PlanRoutes.FeatureFor("/api/okr/objectives"));
        Assert.Equal(CommercialFeature.ExecutiveDashboard, PlanRoutes.FeatureFor("/api/task-management/insights/overview"));
        Assert.Null(PlanRoutes.FeatureFor("/api/task-management/tasks"));

        Assert.True(PlanRoutes.BlockedWhenReadOnly("POST", "/api/task-management/tasks"));
        Assert.True(PlanRoutes.BlockedWhenReadOnly("DELETE", "/api/task-pool/abc"));
        Assert.False(PlanRoutes.BlockedWhenReadOnly("GET", "/api/task-management/tasks"));
        Assert.False(PlanRoutes.BlockedWhenReadOnly("POST", "/api/task-management/tasks/board-details"));
        Assert.False(PlanRoutes.BlockedWhenReadOnly("PUT", "/api/plans/subscription"));
        Assert.False(PlanRoutes.BlockedWhenReadOnly("PUT", "/api/task-management/membership"));
        Assert.False(PlanRoutes.BlockedWhenReadOnly("POST", "/api/identity/auth/refresh"));
    }

    [Fact]
    public void TheEditionAnswer_IsTheHostsFlagNarrowedByThePlan_NeverWiderThanTheHost()
    {
        IEditionFeatures Make(bool hostOn, PlanState? state)
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Edition:Commercial"] = hostOn ? "true" : "false" }).Build();
            var http = new HttpContextAccessor { HttpContext = state is null ? null : new DefaultHttpContext { Items = { [PlanAccess.ItemKey] = state } } };
            return new PlanAwareEditionFeatures(config, http);
        }

        var onlyPool = PlanAccess.Compute(new Subscription { TenantId = Tenant, PlanId = Guid.NewGuid(), StartsOn = Day, ValidUntil = Day.AddDays(5) }, PlanOf(CommercialFeature.TaskPool), Day);
        Assert.True(Make(true, onlyPool).IsEnabled(CommercialFeature.TaskPool));
        Assert.False(Make(true, onlyPool).IsEnabled(CommercialFeature.Okr));
        Assert.False(Make(false, onlyPool).IsEnabled(CommercialFeature.TaskPool)); // the host stays the upper bound
        Assert.True(Make(true, null).IsEnabled(CommercialFeature.Okr)); // no request: the host's answer
        Assert.True(Make(true, PlanState.Legacy).IsEnabled(CommercialFeature.Okr));
    }

    // ---- the service

    [Fact]
    public async Task TheStartingPlansAreThere_BasicHasNoSoldFeatures_EnterpriseHasAll()
    {
        var plans = await _service.ListAsync(false, default);
        Assert.Equal(["basic", "professional", "enterprise"], plans.Select(p => p.Code));
        Assert.Empty(plans[0].Features);
        Assert.Equal(PlanFeatures.Sellable.Count, plans[2].Features.Count);
        Assert.Contains(CommercialFeature.TaskPool, plans[1].Features);
        Assert.DoesNotContain(CommercialFeature.Okr, plans[1].Features);
        Assert.Null(plans[2].MaxUsers);
        Assert.Contains(await _service.ListAsync(true, default), p => p.Code == "trial");
    }

    [Fact]
    public async Task BuyingAPlan_SetsTheSubscriptionAndTheMembershipLimits_WithTheGraceDaysOnTheMembership()
    {
        var result = await _service.AssignAsync(Tenant, new AssignPlanRequest("professional", 3), default);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal("Active", result.Value!.Status);
        Assert.Equal(Day.AddMonths(3).AddDays(-1), result.Value.ValidUntil);
        Assert.Contains(CommercialFeature.TaskPool, result.Value.Features);
        Assert.DoesNotContain(CommercialFeature.Okr, result.Value.Features);

        var set = Assert.Single(_membership.Sets);
        Assert.Equal(100, set.MaxUsers);
        Assert.Equal(Tenant, set.Tenant);
        Assert.Equal(Day.AddMonths(3).AddDays(-1).AddDays(PlanAccess.GraceDays), set.Until);

        // The gate sees it at once.
        var state = await _store.GetAsync(Tenant, default);
        Assert.True(PlanAccess.Allows(state, CommercialFeature.TaskPool));
        Assert.False(PlanAccess.Allows(state, CommercialFeature.Okr));
    }

    [Fact]
    public async Task RenewingThePlanContinuesFromItsEnd()
    {
        await _service.AssignAsync(Tenant, new AssignPlanRequest("basic", 1), default);
        var first = (await _service.GetSubscriptionAsync(Tenant, default)).ValidUntil!.Value;
        var renewed = (await _service.AssignAsync(Tenant, new AssignPlanRequest("basic", 1), default)).Value!;
        Assert.Equal(first.AddDays(1).AddMonths(1).AddDays(-1), renewed.ValidUntil);
    }

    [Fact]
    public async Task TheTrial_IsFourteenDaysWithEverything_AndOnlyOnce()
    {
        var trial = (await _service.StartTrialAsync(Tenant, default)).Value!;
        Assert.Equal("Trial", trial.Status);
        Assert.Equal(Day.AddDays(13), trial.ValidUntil);
        Assert.Equal(PlanFeatures.Sellable.Count, trial.Features.Count);

        await _service.AssignAsync(Tenant, new AssignPlanRequest("basic", 1), default);
        var again = await _service.StartTrialAsync(Tenant, default);
        Assert.True(again.IsFailure);
        Assert.False((await _service.GetSubscriptionAsync(Tenant, default)).TrialAvailable);
    }

    [Fact]
    public async Task AfterTheGraceDays_ThePlanIsReadOnlyAndTheSoldFeaturesAreOff()
    {
        await _service.AssignAsync(Tenant, new AssignPlanRequest("professional", 1), default);
        _clock.Day = Day.AddMonths(1).AddDays(-1).AddDays(PlanAccess.GraceDays + 1);
        _store.Invalidate(Tenant);
        var state = await _store.GetAsync(Tenant, default);
        Assert.Equal(PlanStatus.ReadOnly, state.Status);
        Assert.False(PlanAccess.Allows(state, CommercialFeature.TaskPool));
    }

    [Fact]
    public async Task MovingToASmallerPlan_IsRefusedWhileTheOrganizationUsesMore()
    {
        _membership.Users = 40;
        var refused = await _service.AssignAsync(Tenant, new AssignPlanRequest("basic", 1), default);
        Assert.True(refused.IsFailure);
        Assert.Empty(_membership.Sets);

        _membership.Users = 10;
        Assert.True((await _service.AssignAsync(Tenant, new AssignPlanRequest("basic", 1), default)).IsSuccess);
    }

    [Fact]
    public async Task APlanCanBeEditedByAnAdmin_ButOnlyWithSellableFeaturesAndAValidCode()
    {
        var created = await _service.SaveAsync(null, new SavePlanRequest("team", "تیمی", null, 1000, 10000, 30, 1000, [CommercialFeature.Okr]), default);
        Assert.True(created.IsSuccess);
        Assert.True((await _service.SaveAsync(null, new SavePlanRequest("team", "تکراری", null, 0, 0, null, null, []), default)).IsFailure);
        Assert.True((await _service.SaveAsync(null, new SavePlanRequest("Bad Code", "x", null, 0, 0, null, null, []), default)).IsFailure);
        Assert.True((await _service.SaveAsync(null, new SavePlanRequest("other", "x", null, 0, 0, null, null, [CommercialFeature.Mfa]), default)).IsFailure);

        // Changing a plan reaches the organizations on it.
        await _service.AssignAsync(Tenant, new AssignPlanRequest("team", 1), default);
        Assert.False(PlanAccess.Allows(await _store.GetAsync(Tenant, default), CommercialFeature.TaskPool));
        await _service.SaveAsync(created.Value!.Id, new SavePlanRequest("team", "تیمی", null, 1000, 10000, 30, 1000, [CommercialFeature.TaskPool]), default);
        Assert.True(PlanAccess.Allows(await _store.GetAsync(Tenant, default), CommercialFeature.TaskPool));
    }

    // ---- the gate in the pipeline

    private async Task<(int Status, bool Reached)> Send(string method, string path)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "u")], "test"));
        var services = new ServiceCollection();
        services.AddSingleton<ICurrentUserContext>(new User());
        context.RequestServices = services.BuildServiceProvider();
        var reached = false;
        await new PlanGateMiddleware(_ => { reached = true; return Task.CompletedTask; }, _store).InvokeAsync(context);
        return (context.Response.StatusCode, reached);
    }

    private sealed class User : ICurrentUserContext
    {
        public Guid? UserId => Guid.NewGuid();
        public Guid? TenantId => Tenant;
        public string? Email => null;
        public string? IpAddress => null;
    }

    [Fact]
    public async Task TheGate_RefusesAFeatureTheOrganizationsPlanLacks_AndLetsTheRestThrough()
    {
        await _service.AssignAsync(Tenant, new AssignPlanRequest("basic", 1), default);
        var (status, reached) = await Send("GET", "/api/team-capacity");
        Assert.Equal(403, status);
        Assert.False(reached);
        Assert.True((await Send("GET", "/api/task-management/tasks")).Reached);

        await _service.AssignAsync(Tenant, new AssignPlanRequest("professional", 1), default);
        Assert.True((await Send("GET", "/api/team-capacity")).Reached);
        Assert.False((await Send("GET", "/api/okr/objectives")).Reached);
    }

    [Fact]
    public async Task TheGate_LeavesALegacyOrganizationAlone()
    {
        Assert.True((await Send("GET", "/api/okr/objectives")).Reached);
        Assert.True((await Send("POST", "/api/task-management/tasks")).Reached);
    }

    [Fact]
    public async Task TheGate_OncePastTheGraceDays_RefusesChangesButNotReading()
    {
        await _service.AssignAsync(Tenant, new AssignPlanRequest("professional", 1), default);
        _clock.Day = Day.AddMonths(1).AddDays(PlanAccess.GraceDays + 2);
        _store.Invalidate(Tenant);
        Assert.False((await Send("POST", "/api/task-management/tasks")).Reached);
        Assert.True((await Send("GET", "/api/task-management/tasks")).Reached);
        Assert.True((await Send("POST", "/api/task-management/tasks/board-details")).Reached);
        Assert.True((await Send("PUT", "/api/plans/subscription")).Reached); // renewing must stay possible
    }

    // ---- orders

    private static readonly Guid Buyer = Guid.NewGuid();
    private static readonly Guid Staff = Guid.NewGuid();

    private Task<Result<OrderDto>> Order(string code = "professional", int months = 3) =>
        _service.CreateOrderAsync(Tenant, Buyer, new CreateOrderRequest(code, months), default);

    [Fact]
    public async Task AnOrder_PricesTheMonthsPlusTenPercentTax()
    {
        var order = (await Order("basic", 3)).Value!;
        Assert.Equal(1_470_000m, order.Subtotal);
        Assert.Equal(147_000m, order.Tax);
        Assert.Equal(1_617_000m, order.Total);
        Assert.Equal("Pending", order.Status);
    }

    [Fact]
    public async Task AYearUsesTheYearlyPrice()
    {
        Assert.Equal(4_900_000m, (await Order("basic", 12)).Value!.Subtotal);
    }

    [Fact]
    public async Task OnlyOneOpenOrderPerOrganization_AndNoOddLengthsOrHiddenPlans()
    {
        Assert.True((await Order()).IsSuccess);
        Assert.True((await Order()).IsFailure);
        await _service.CancelOrderAsync(Tenant, Buyer, (await _service.ListMyOrdersAsync(Tenant, default))[0].Id, default);
        Assert.True((await Order(months: 5)).IsFailure);
        Assert.True((await Order("trial")).IsFailure);
        Assert.True((await Order()).IsSuccess);
    }

    [Fact]
    public async Task ApprovingGivesThePlanAndTheMembership_OnlyOnce()
    {
        var id = (await Order("professional", 3)).Value!.Id;
        var approved = await _service.ApproveOrderAsync(Staff, id, new DecideOrderRequest("paid"), default);
        Assert.True(approved.IsSuccess);
        Assert.Equal("Approved", approved.Value!.Status);
        Assert.Equal("professional", (await _service.GetSubscriptionAsync(Tenant, default)).PlanCode);
        Assert.Single(_membership.Sets);
        Assert.True((await _service.ApproveOrderAsync(Staff, id, new DecideOrderRequest(null), default)).IsFailure);
        Assert.Single(_membership.Sets);
    }

    [Fact]
    public async Task RejectingNeedsAReason_AndLeavesThePlanAlone()
    {
        var id = (await Order()).Value!.Id;
        Assert.True((await _service.RejectOrderAsync(Staff, id, new DecideOrderRequest(" "), default)).IsFailure);
        var rejected = await _service.RejectOrderAsync(Staff, id, new DecideOrderRequest("no payment"), default);
        Assert.Equal("Rejected", rejected.Value!.Status);
        Assert.Empty(_membership.Sets);
        Assert.True((await _service.CancelOrderAsync(Tenant, Buyer, id, default)).IsFailure);
    }

    [Fact]
    public async Task AnOrderOfAnotherOrganization_CannotBeCancelled()
    {
        var id = (await Order()).Value!.Id;
        Assert.True((await _service.CancelOrderAsync(Guid.NewGuid(), Buyer, id, default)).IsFailure);
    }

    [Fact]
    public async Task ApprovingASmallerPlanThanTheUsage_PutsTheOrderBackToWaiting()
    {
        var id = (await Order("basic", 1)).Value!.Id;
        _membership.Users = 40;
        Assert.True((await _service.ApproveOrderAsync(Staff, id, new DecideOrderRequest(null), default)).IsFailure);
        Assert.Equal("Pending", (await _service.ListMyOrdersAsync(Tenant, default))[0].Status);
    }

    // ---- sandbox payment and invoices

    private PlanService Sandbox() => new(_db, _membership, _store, _clock,
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Plans:Gateway"] = "Sandbox" }).Build());

    [Fact]
    public async Task WithoutTheSandbox_OnlinePaymentIsRefused()
    {
        var id = (await Order()).Value!.Id;
        Assert.True((await _service.StartPaymentAsync(Tenant, Buyer, id, default)).IsFailure);
    }

    [Fact]
    public async Task ASuccessfulSandboxPayment_ApprovesTheOrder_ActivatesThePlan_AndIssuesOneInvoice()
    {
        var svc = Sandbox();
        var id = (await svc.CreateOrderAsync(Tenant, Buyer, new CreateOrderRequest("basic", 3), default)).Value!.Id;
        var payment = (await svc.StartPaymentAsync(Tenant, Buyer, id, default)).Value!;
        Assert.Equal(1_617_000m, payment.Amount);

        var done = await svc.CompleteSandboxPaymentAsync(Tenant, payment.Id, true, default);
        Assert.Equal("Approved", done.Value!.Status);
        Assert.Equal("basic", (await svc.GetSubscriptionAsync(Tenant, default)).PlanCode);

        var invoice = Assert.Single(await svc.ListInvoicesAsync(Tenant, default));
        Assert.Equal("INV-2026-00001", invoice.Number);
        Assert.Equal((1_470_000m, 147_000m, 1_617_000m, "online"), (invoice.Subtotal, invoice.Tax, invoice.Total, invoice.PaidBy));
        Assert.Equal(Day.AddMonths(3).AddDays(-1), invoice.PeriodEnd);

        Assert.True((await svc.CompleteSandboxPaymentAsync(Tenant, payment.Id, true, default)).IsFailure);
        Assert.Single(await svc.ListInvoicesAsync(Tenant, default));
    }

    [Fact]
    public async Task AFailedSandboxPayment_LeavesTheOrderOpen_AndALaterOneCanSucceed()
    {
        var svc = Sandbox();
        var id = (await svc.CreateOrderAsync(Tenant, Buyer, new CreateOrderRequest("basic", 1), default)).Value!.Id;
        var first = (await svc.StartPaymentAsync(Tenant, Buyer, id, default)).Value!;
        Assert.True((await svc.CompleteSandboxPaymentAsync(Tenant, first.Id, false, default)).IsFailure);
        Assert.Equal("Pending", (await svc.ListMyOrdersAsync(Tenant, default))[0].Status);
        Assert.Empty(await svc.ListInvoicesAsync(Tenant, default));

        var second = (await svc.StartPaymentAsync(Tenant, Buyer, id, default)).Value!;
        Assert.True((await svc.CompleteSandboxPaymentAsync(Tenant, second.Id, true, default)).IsSuccess);
    }

    [Fact]
    public async Task APaymentOfAnotherOrganization_IsNotFound_AndTwoPaymentsCannotBothApprove()
    {
        var svc = Sandbox();
        var id = (await svc.CreateOrderAsync(Tenant, Buyer, new CreateOrderRequest("basic", 1), default)).Value!.Id;
        var a = (await svc.StartPaymentAsync(Tenant, Buyer, id, default)).Value!;
        var b = (await svc.StartPaymentAsync(Tenant, Buyer, id, default)).Value!;
        Assert.True((await svc.CompleteSandboxPaymentAsync(Guid.NewGuid(), a.Id, true, default)).IsFailure);
        Assert.True((await svc.CompleteSandboxPaymentAsync(Tenant, a.Id, true, default)).IsSuccess);
        Assert.True((await svc.CompleteSandboxPaymentAsync(Tenant, b.Id, true, default)).IsFailure);
        Assert.Single(_membership.Sets);
        Assert.Single(await svc.ListInvoicesAsync(Tenant, default));
    }

    [Fact]
    public async Task ASellerApproval_IssuesAManualInvoice_AndNumbersContinue()
    {
        var first = (await Order("basic", 1)).Value!.Id;
        await _service.ApproveOrderAsync(Staff, first, new DecideOrderRequest(null), default);
        var second = (await Order("basic", 1)).Value!.Id;
        await _service.ApproveOrderAsync(Staff, second, new DecideOrderRequest(null), default);
        var invoices = await _service.ListInvoicesAsync(Tenant, default);
        Assert.Equal(["INV-2026-00002", "INV-2026-00001"], invoices.Select(i => i.Number).Order(StringComparer.Ordinal).Reverse().ToArray());
        Assert.All(invoices, i => Assert.Equal("manual", i.PaidBy));
        Assert.Empty(await _service.ListInvoicesAsync(Guid.NewGuid(), default));
    }

    // ---- changing plans

    [Fact]
    public async Task MovingToAnotherPlan_CreditsTheUnusedRestOfThePaidOne()
    {
        await _service.AssignAsync(Tenant, new AssignPlanRequest("basic", 3), default); // 90 days
        var quote = (await _service.QuoteAsync(Tenant, "professional", 1, default)).Value!;
        Assert.Equal((1_900_000m, 1_470_000m, 43_000m, 473_000m, false), (quote.Subtotal, quote.Credit, quote.Tax, quote.Total, quote.IsRenewal));

        var order = (await Order("professional", 1)).Value!;
        Assert.Equal((quote.Credit, quote.Total), (order.Credit, order.Total));
        await _service.ApproveOrderAsync(Staff, order.Id, new DecideOrderRequest(null), default);
        Assert.Equal(1_470_000m, Assert.Single(await _service.ListInvoicesAsync(Tenant, default)).Credit);
    }

    [Fact]
    public async Task TheCredit_NeverExceedsThePrice_AndHalfwayThroughItIsProRata()
    {
        await _service.AssignAsync(Tenant, new AssignPlanRequest("enterprise", 1), default);
        _clock.Day = Day.AddDays(15);
        var downgrade = (await _service.QuoteAsync(Tenant, "basic", 1, default)).Value!;
        Assert.Equal(downgrade.Subtotal, downgrade.Credit);
        Assert.Equal(0m, downgrade.Total);
    }

    [Fact]
    public async Task RenewingTheSamePlan_AndOrderingDuringTheTrial_HaveNoCredit()
    {
        await _service.AssignAsync(Tenant, new AssignPlanRequest("basic", 3), default);
        var renewal = (await _service.QuoteAsync(Tenant, "basic", 1, default)).Value!;
        Assert.True(renewal.IsRenewal);
        Assert.Equal(0m, renewal.Credit);

        var other = Guid.NewGuid();
        await _service.StartTrialAsync(other, default);
        Assert.Equal(0m, (await _service.QuoteAsync(other, "professional", 1, default)).Value!.Credit);
        Assert.Equal(0m, (await _service.QuoteAsync(Guid.NewGuid(), "professional", 1, default)).Value!.Credit);
    }

    // ---- requests from the public plans page

    private static CreateLeadRequest Lead(string org = "شرکت نمونه", string phone = "09121234567", string? plan = "basic") =>
        new(org, "علی رضایی", phone, null, plan, false, null);

    [Fact]
    public async Task AVisitorRequest_IsStored_AndTheSellerCanMarkItHandled()
    {
        Assert.True((await _service.CreateLeadAsync(Lead(), default)).IsSuccess);
        var lead = Assert.Single(await _service.ListLeadsAsync(default));
        Assert.Equal(("شرکت نمونه", "basic", false), (lead.Organization, lead.PlanCode, lead.Handled));
        Assert.True((await _service.SetLeadHandledAsync(lead.Id, true, default)).IsSuccess);
        Assert.True(Assert.Single(await _service.ListLeadsAsync(default)).Handled);
        Assert.True((await _service.SetLeadHandledAsync(Guid.NewGuid(), true, default)).IsFailure);
    }

    [Theory]
    [InlineData("", "09121234567", "basic")]
    [InlineData("شرکت", "123", "basic")]
    [InlineData("شرکت", "abc09121234567", "basic")]
    [InlineData("شرکت", "09121234567", "trial")]
    [InlineData("شرکت", "09121234567", "nope")]
    public async Task ABadRequest_IsRefused(string org, string phone, string plan)
    {
        Assert.True((await _service.CreateLeadAsync(Lead(org, phone, plan), default)).IsFailure);
        Assert.Empty(await _service.ListLeadsAsync(default));
    }
}
