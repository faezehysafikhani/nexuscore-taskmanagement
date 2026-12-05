using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using NexusCore.SharedKernel.Results;
using System.Text.RegularExpressions;

namespace Nexus.Integrations.Plans;

public sealed record PlanDto(
    Guid Id, string Code, string Name, string? Description, decimal MonthlyPrice, decimal YearlyPrice, int? MaxUsers, int? MaxStorageMb,
    IReadOnlyList<string> Features, bool IsActive, bool IsPublic, int SortOrder);

public sealed record SavePlanRequest(
    string Code, string Name, string? Description, decimal MonthlyPrice, decimal YearlyPrice, int? MaxUsers, int? MaxStorageMb,
    IReadOnlyList<string>? Features, bool IsActive = true, bool IsPublic = true, int SortOrder = 0);

/// <summary>The organization's plan. <see cref="Features"/> is every sellable feature for a legacy organization.</summary>
public sealed record SubscriptionDto(
    string Status, bool Legacy, string? PlanCode, string? PlanName, bool IsTrial, DateOnly? StartsOn, DateOnly? ValidUntil, DateOnly? GraceEndsOn,
    int? DaysLeft, IReadOnlyList<string> Features, bool TrialAvailable);

/// <summary>The seller gives an organization a plan for <see cref="Months"/> months.</summary>
public sealed record AssignPlanRequest(string PlanCode, int? Months = null);

/// <summary>An organization's order: the plan and how many months (1, 3, 6 or 12); the reference is free text for the seller.</summary>
public sealed record CreateOrderRequest(string PlanCode, int Months, string? Reference = null);

public sealed record DecideOrderRequest(string? Note);

public sealed record OrderDto(
    Guid Id, Guid TenantId, string PlanCode, string PlanName, int Months, decimal Subtotal, decimal Credit, decimal TaxPercent, decimal Tax, decimal Total,
    string? Reference, string Status, Guid RequestedByUserId, string? RequestedByName, DateTimeOffset CreatedAtUtc, DateTimeOffset? DecidedAtUtc, string? DecisionNote);

/// <summary>What an order would cost: the price, the credit for the unused rest of the current plan, the tax and the total.</summary>
public sealed record QuoteDto(string PlanCode, string PlanName, int Months, decimal Subtotal, decimal Credit, decimal TaxPercent, decimal Tax, decimal Total, bool IsRenewal);

/// <summary>What the sign-in page shows without signing in: the public plans, the tax and how to reach the seller.</summary>
public sealed record PublicPlansDto(IReadOnlyList<PlanDto> Plans, decimal TaxPercent, string? Contact);

/// <summary>What a visitor sends from the plans page.</summary>
public sealed record CreateLeadRequest(string Organization, string ContactName, string Phone, string? Email, string? PlanCode, bool WantsTrial, string? Note);

public sealed record LeadDto(Guid Id, string Organization, string ContactName, string Phone, string? Email, string? PlanCode, bool WantsTrial, string? Note, DateTimeOffset CreatedAtUtc, bool Handled);

public sealed record PaymentDto(Guid Id, Guid OrderId, decimal Amount, string Gateway, string Status);

/// <summary>Whether the sandbox gateway is on, and the result a test payment is given.</summary>
public sealed record SandboxResultRequest(bool Success);

public sealed record InvoiceDto(
    Guid Id, string Number, Guid OrderId, Guid TenantId, string PlanName, int Months, DateOnly PeriodStart, DateOnly PeriodEnd,
    decimal Subtotal, decimal Credit, decimal TaxPercent, decimal Tax, decimal Total, string PaidBy, DateTimeOffset IssuedAtUtc);

public interface IPlanService
{
    bool SandboxEnabled { get; }

    /// <summary>A visitor asks to buy or try a plan (no sign-in). Validated, and capped so nobody can fill the table.</summary>
    Task<Result> CreateLeadAsync(CreateLeadRequest request, CancellationToken ct);
    Task<IReadOnlyList<LeadDto>> ListLeadsAsync(CancellationToken ct);
    Task<Result> SetLeadHandledAsync(Guid id, bool handled, CancellationToken ct);

    /// <summary>The page before signing in: public plans, tax and the seller's contact text (<c>Plans:Contact</c>).</summary>
    Task<PublicPlansDto> PublicAsync(CancellationToken ct);

    /// <summary>The price of an order before it is placed.</summary>
    Task<Result<QuoteDto>> QuoteAsync(Guid tenantId, string planCode, int months, CancellationToken ct);

    /// <summary>Starts paying an open order of the organization through the (sandbox) gateway.</summary>
    Task<Result<PaymentDto>> StartPaymentAsync(Guid tenantId, Guid userId, Guid orderId, CancellationToken ct);

    /// <summary>Finishes a sandbox payment: success approves the order, activates the plan and issues the invoice.</summary>
    Task<Result<OrderDto>> CompleteSandboxPaymentAsync(Guid tenantId, Guid paymentId, bool success, CancellationToken ct);

    Task<IReadOnlyList<InvoiceDto>> ListInvoicesAsync(Guid? tenantId, CancellationToken ct);

    Task<IReadOnlyList<PlanDto>> ListAsync(bool includeHidden, CancellationToken ct);
    Task<Result<PlanDto>> SaveAsync(Guid? id, SavePlanRequest request, CancellationToken ct);
    Task<SubscriptionDto> GetSubscriptionAsync(Guid tenantId, CancellationToken ct);

    /// <summary>The organization's own 14-day trial (once).</summary>
    Task<Result<SubscriptionDto>> StartTrialAsync(Guid tenantId, CancellationToken ct);

    /// <summary>The seller gives an organization a plan without an order.</summary>
    Task<Result<SubscriptionDto>> AssignAsync(Guid tenantId, AssignPlanRequest request, CancellationToken ct);

    Task<Result<OrderDto>> CreateOrderAsync(Guid tenantId, Guid userId, CreateOrderRequest request, CancellationToken ct);
    Task<IReadOnlyList<OrderDto>> ListMyOrdersAsync(Guid tenantId, CancellationToken ct);
    Task<Result<OrderDto>> CancelOrderAsync(Guid tenantId, Guid userId, Guid id, CancellationToken ct);

    /// <summary>Every organization's orders, newest first (the seller's view).</summary>
    Task<IReadOnlyList<OrderDto>> ListAllOrdersAsync(OrderStatus? status, CancellationToken ct);
    Task<Result<OrderDto>> ApproveOrderAsync(Guid staffUserId, Guid id, DecideOrderRequest request, CancellationToken ct);
    Task<Result<OrderDto>> RejectOrderAsync(Guid staffUserId, Guid id, DecideOrderRequest request, CancellationToken ct);
}

public sealed partial class PlanService(PlansDbContext db, ITenantMembershipGateway membership, PlanStateStore store, TimeProvider clock, IConfiguration configuration) : IPlanService
{
    public static readonly int[] OrderMonths = [1, 3, 6, 12];

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    /// <summary>The value-added tax on an order, in percent (<c>Plans:TaxPercent</c>, 10 when unset).</summary>
    private decimal TaxPercent => configuration.GetValue<decimal?>("Plans:TaxPercent") is { } t and >= 0 and <= 100 ? t : 10m;

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{1,49}$")]
    private static partial Regex CodePattern();

    public static PlanDto ToDto(Plan p) => new(p.Id, p.Code, p.Name, p.Description, p.MonthlyPrice, p.YearlyPrice, p.MaxUsers, p.MaxStorageMb,
        PlanFeatures.Parse(p.FeaturesCsv), p.IsActive, p.IsPublic, p.SortOrder);

    public async Task<IReadOnlyList<PlanDto>> ListAsync(bool includeHidden, CancellationToken ct) =>
        (await db.Plans.AsNoTracking().Where(p => includeHidden || (p.IsActive && p.IsPublic)).OrderBy(p => p.SortOrder).ThenBy(p => p.Name).ToListAsync(ct))
        .Select(ToDto).ToList();

    public async Task<Result<PlanDto>> SaveAsync(Guid? id, SavePlanRequest request, CancellationToken ct)
    {
        var code = (request.Code ?? string.Empty).Trim().ToLowerInvariant();
        if (!CodePattern().IsMatch(code))
        {
            return Result.Failure<PlanDto>(Error.Validation("The plan code is 2-50 lowercase letters, digits, - or _."));
        }

        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 100 || (request.Description?.Length ?? 0) > 500
            || request.MonthlyPrice < 0 || request.YearlyPrice < 0 || request.MaxUsers is < 1 or > 1_000_000 || request.MaxStorageMb is < 1 or > 100_000_000)
        {
            return Result.Failure<PlanDto>(Error.Validation("The plan needs a name, non-negative prices and positive limits."));
        }

        var features = request.Features ?? [];
        if (features.Any(f => !PlanFeatures.Sellable.Contains(f)))
        {
            return Result.Failure<PlanDto>(Error.Validation("A feature in the list cannot be sold in a plan."));
        }

        var plan = id is { } existing ? await db.Plans.FirstOrDefaultAsync(p => p.Id == existing, ct) : null;
        if (id is not null && plan is null)
        {
            return Result.Failure<PlanDto>(Error.NotFound("Plan not found."));
        }

        if (await db.Plans.AnyAsync(p => p.Code == code && (plan == null || p.Id != plan.Id), ct))
        {
            return Result.Failure<PlanDto>(Error.Conflict("A plan with this code already exists."));
        }

        if (plan is null)
        {
            plan = new Plan { Id = Guid.NewGuid() };
            db.Plans.Add(plan);
        }

        plan.Code = code;
        plan.Name = request.Name.Trim();
        plan.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        plan.MonthlyPrice = request.MonthlyPrice;
        plan.YearlyPrice = request.YearlyPrice;
        plan.MaxUsers = request.MaxUsers;
        plan.MaxStorageMb = request.MaxStorageMb;
        plan.FeaturesCsv = PlanFeatures.Join(features);
        plan.IsActive = request.IsActive;
        plan.IsPublic = request.IsPublic;
        plan.SortOrder = request.SortOrder;
        await db.SaveChangesAsync(ct);
        // Organizations on this plan see the change at once.
        foreach (var tenant in await db.Subscriptions.Where(s => s.PlanId == plan.Id).Select(s => s.TenantId).ToListAsync(ct))
        {
            store.Invalidate(tenant);
        }

        return Result.Success(ToDto(plan));
    }

    public async Task<SubscriptionDto> GetSubscriptionAsync(Guid tenantId, CancellationToken ct)
    {
        var state = await PlanStateStore.LoadAsync(db, tenantId, Today, ct);
        var used = await db.Subscriptions.AsNoTracking().Where(s => s.TenantId == tenantId).Select(s => s.TrialUsedOn).FirstOrDefaultAsync(ct);
        // A legacy organization has everything already; the others may try once.
        return ToDto(state, trialAvailable: state.Status != PlanStatus.Legacy && used is null);
    }

    private static SubscriptionDto ToDto(PlanState s, bool trialAvailable) => new(
        s.Status.ToString(), s.Status == PlanStatus.Legacy, s.PlanCode, s.PlanName, s.IsTrial, s.StartsOn, s.ValidUntil, s.GraceEndsOn, s.DaysLeft,
        s.Features is null ? PlanFeatures.Sellable : s.Features.OrderBy(f => f).ToList(), trialAvailable);

    // ---- giving an organization a plan (the seller, an approved order, the trial)

    public async Task<Result<SubscriptionDto>> StartTrialAsync(Guid tenantId, CancellationToken ct)
    {
        var plan = await db.Plans.FirstOrDefaultAsync(p => p.Code == PlansSchema.TrialCode, ct);
        return plan is null
            ? Result.Failure<SubscriptionDto>(Error.NotFound("The trial plan is not set up."))
            : await ActivateAsync(tenantId, plan, 1, trial: true, ct);
    }

    public async Task<Result<SubscriptionDto>> AssignAsync(Guid tenantId, AssignPlanRequest request, CancellationToken ct)
    {
        var code = (request.PlanCode ?? string.Empty).Trim().ToLowerInvariant();
        var plan = await db.Plans.FirstOrDefaultAsync(p => p.Code == code, ct);
        if (plan is null || !plan.IsActive)
        {
            return Result.Failure<SubscriptionDto>(Error.NotFound("Plan not found."));
        }

        if (plan.Code == PlansSchema.TrialCode)
        {
            return Result.Failure<SubscriptionDto>(Error.Validation("The trial plan is started as a trial."));
        }

        var months = request.Months ?? 1;
        return months is < 1 or > 60
            ? Result.Failure<SubscriptionDto>(Error.Validation("A plan is given for 1 to 60 months."))
            : await ActivateAsync(tenantId, plan, months, trial: false, ct);
    }

    private async Task<Result<SubscriptionDto>> ActivateAsync(Guid tenantId, Plan plan, int months, bool trial, CancellationToken ct)
    {
        var today = Today;
        var current = await db.Subscriptions.FirstOrDefaultAsync(s => s.TenantId == tenantId, ct);
        if (trial && current?.TrialUsedOn is not null)
        {
            return Result.Failure<SubscriptionDto>(Error.Conflict("This organization has had its trial already."));
        }

        // Moving to a smaller plan only when what the organization uses fits in it.
        var (users, bytes) = await membership.UsageAsync(tenantId, ct);
        if (plan.MaxUsers is { } maxUsers && users > maxUsers)
        {
            return Result.Failure<SubscriptionDto>(Error.Conflict($"The organization has {users} users, more than this plan's {maxUsers}; deactivate some first."));
        }

        if (plan.MaxStorageMb is { } maxMb && bytes > maxMb * 1024L * 1024L)
        {
            return Result.Failure<SubscriptionDto>(Error.Conflict("The organization uses more file space than this plan allows; delete some files first."));
        }

        // A renewal of the same plan continues from where it ends; anything else starts today.
        var start = today;
        var renewal = false;
        if (!trial && current is { IsTrial: false, ValidUntil: { } until } && current.PlanId == plan.Id && until >= today)
        {
            start = until.AddDays(1);
            renewal = true;
        }

        var validUntil = trial ? today.AddDays(PlanAccess.TrialDays - 1) : start.AddMonths(months).AddDays(-1);

        // The limits and the end date go to the organization's membership, which the user and file limits already read; its end
        // is the end of the grace days, so those still work until then.
        await membership.SetAsync(tenantId, plan.Name, plan.MaxUsers, plan.MaxStorageMb, renewal ? current!.StartsOn : today,
            validUntil.AddDays(PlanAccess.GraceDays), $"plan:{plan.Code}", ct);

        if (current is null)
        {
            current = new Subscription { TenantId = tenantId };
            db.Subscriptions.Add(current);
        }

        current.PlanId = plan.Id;
        current.StartsOn = renewal ? current.StartsOn : today;
        current.ValidUntil = validUntil;
        current.IsTrial = trial;
        current.TrialUsedOn = trial ? today : current.TrialUsedOn;
        current.UpdatedAtUtc = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        store.Invalidate(tenantId);
        return Result.Success(await GetSubscriptionAsync(tenantId, ct));
    }

    // ---- orders

    /// <summary>What an order for the plan costs: a year uses the yearly price, any other length the monthly price for each month.</summary>
    public static decimal Subtotal(Plan plan, int months) => months == 12 ? plan.YearlyPrice : plan.MonthlyPrice * months;

    private readonly record struct Price(decimal Subtotal, decimal Credit, decimal Percent, decimal Tax, decimal Total, bool IsRenewal);

    /// <summary>
    /// The price of a plan for some months. Renewing the plan the organization has continues from its end at the full price. Moving to
    /// another plan starts today, so the unused rest of the paid plan (days left at its monthly price over 30) is credited, never more
    /// than the new price. A trial has nothing to credit.
    /// </summary>
    private async Task<Price> PriceAsync(Guid tenantId, Plan plan, int months, CancellationToken ct)
    {
        var subtotal = Subtotal(plan, months);
        var credit = 0m;
        var renewal = false;
        var current = await db.Subscriptions.AsNoTracking().FirstOrDefaultAsync(s => s.TenantId == tenantId, ct);
        if (current is { IsTrial: false, ValidUntil: { } until } && until >= Today)
        {
            if (current.PlanId == plan.Id)
            {
                renewal = true;
            }
            else if (await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Id == current.PlanId, ct) is { } paid)
            {
                var daysLeft = until.DayNumber - Today.DayNumber + 1;
                credit = Math.Min(subtotal, Math.Round(paid.MonthlyPrice / 30m * daysLeft, 0, MidpointRounding.AwayFromZero));
            }
        }

        var percent = TaxPercent;
        var tax = Math.Round((subtotal - credit) * percent / 100m, 0, MidpointRounding.AwayFromZero);
        return new Price(subtotal, credit, percent, tax, subtotal - credit + tax, renewal);
    }

    public async Task<Result<QuoteDto>> QuoteAsync(Guid tenantId, string planCode, int months, CancellationToken ct)
    {
        var code = (planCode ?? string.Empty).Trim().ToLowerInvariant();
        var plan = await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == code, ct);
        if (plan is null || !plan.IsActive || !plan.IsPublic)
        {
            return Result.Failure<QuoteDto>(Error.NotFound("Plan not found."));
        }

        if (!OrderMonths.Contains(months))
        {
            return Result.Failure<QuoteDto>(Error.Validation("An order is for 1, 3, 6 or 12 months."));
        }

        var p = await PriceAsync(tenantId, plan, months, ct);
        return Result.Success(new QuoteDto(plan.Code, plan.Name, months, p.Subtotal, p.Credit, p.Percent, p.Tax, p.Total, p.IsRenewal));
    }

    public async Task<Result<OrderDto>> CreateOrderAsync(Guid tenantId, Guid userId, CreateOrderRequest request, CancellationToken ct)
    {
        var code = (request.PlanCode ?? string.Empty).Trim().ToLowerInvariant();
        var plan = await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == code, ct);
        if (plan is null || !plan.IsActive || !plan.IsPublic)
        {
            return Result.Failure<OrderDto>(Error.NotFound("Plan not found."));
        }

        if (!OrderMonths.Contains(request.Months) || (request.Reference?.Length ?? 0) > 300)
        {
            return Result.Failure<OrderDto>(Error.Validation("An order is for 1, 3, 6 or 12 months; the note is at most 300 characters."));
        }

        if (await db.Orders.AnyAsync(o => o.TenantId == tenantId && o.Status == OrderStatus.Pending, ct))
        {
            return Result.Failure<OrderDto>(Error.Conflict("There is an open order already; wait for its answer or cancel it."));
        }

        // Refused now rather than when the seller looks at it.
        var (users, bytes) = await membership.UsageAsync(tenantId, ct);
        if ((plan.MaxUsers is { } mu && users > mu) || (plan.MaxStorageMb is { } ms && bytes > ms * 1024L * 1024L))
        {
            return Result.Failure<OrderDto>(Error.Conflict("The organization uses more users or file space than this plan allows."));
        }

        var price = await PriceAsync(tenantId, plan, request.Months, ct);
        var order = new PlanOrder
        {
            Id = Guid.NewGuid(), TenantId = tenantId, PlanId = plan.Id, PlanCode = plan.Code, PlanName = plan.Name, Months = request.Months,
            Subtotal = price.Subtotal, Credit = price.Credit, TaxPercent = price.Percent, Tax = price.Tax, Total = price.Total,
            Reference = string.IsNullOrWhiteSpace(request.Reference) ? null : request.Reference.Trim(),
            Status = OrderStatus.Pending, RequestedByUserId = userId, CreatedAtUtc = clock.GetUtcNow(),
        };
        db.Orders.Add(order);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The one-open-order index caught a second order placed at the same moment.
            db.Entry(order).State = EntityState.Detached;
            return Result.Failure<OrderDto>(Error.Conflict("There is an open order already; wait for its answer or cancel it."));
        }

        return Result.Success(await ToDtoAsync(order, ct));
    }

    public async Task<IReadOnlyList<OrderDto>> ListMyOrdersAsync(Guid tenantId, CancellationToken ct) =>
        await ToDtosAsync(Newest(await db.Orders.AsNoTracking().Where(o => o.TenantId == tenantId).ToListAsync(ct), 100), ct);

    public async Task<IReadOnlyList<OrderDto>> ListAllOrdersAsync(OrderStatus? status, CancellationToken ct) =>
        await ToDtosAsync(Newest(await db.Orders.AsNoTracking().Where(o => status == null || o.Status == status).ToListAsync(ct), 200), ct);

    // Sorted here: the date is a DateTimeOffset, which not every database can sort by.
    private static IReadOnlyList<PlanOrder> Newest(List<PlanOrder> orders, int take) => orders.OrderByDescending(o => o.CreatedAtUtc).Take(take).ToList();

    public async Task<Result<OrderDto>> CancelOrderAsync(Guid tenantId, Guid userId, Guid id, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id && o.TenantId == tenantId, ct);
        if (order is null)
        {
            return Result.Failure<OrderDto>(Error.NotFound("Order not found."));
        }

        var changed = await db.Orders.Where(o => o.Id == id && o.Status == OrderStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Cancelled).SetProperty(o => o.DecidedAtUtc, clock.GetUtcNow()).SetProperty(o => o.DecidedByUserId, userId), ct);
        return changed == 0
            ? Result.Failure<OrderDto>(Error.Conflict("The order has been decided already."))
            : Result.Success(await ToDtoAsync(await db.Orders.AsNoTracking().FirstAsync(o => o.Id == id, ct), ct));
    }

    public async Task<Result<OrderDto>> ApproveOrderAsync(Guid staffUserId, Guid id, DecideOrderRequest request, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null)
        {
            return Result.Failure<OrderDto>(Error.NotFound("Order not found."));
        }

        var plan = await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Id == order.PlanId, ct);
        if (plan is null)
        {
            return Result.Failure<OrderDto>(Error.Conflict("The plan of this order no longer exists."));
        }

        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        return await TakeAndActivateAsync(order, plan, staffUserId, note, "manual", ct);
    }

    /// <summary>
    /// Taking the order is one conditional update, so two approvals (or an approval and a payment) at once cannot both give the plan.
    /// Then the plan starts and the invoice is issued; if the plan cannot be given the order goes back to waiting.
    /// </summary>
    private async Task<Result<OrderDto>> TakeAndActivateAsync(PlanOrder order, Plan plan, Guid? decidedBy, string? note, string paidBy, CancellationToken ct)
    {
        var id = order.Id;
        var now = clock.GetUtcNow();
        var taken = await db.Orders.Where(o => o.Id == id && o.Status == OrderStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Approved).SetProperty(o => o.DecidedByUserId, decidedBy)
                .SetProperty(o => o.DecidedAtUtc, now).SetProperty(o => o.DecisionNote, note), ct);
        if (taken == 0)
        {
            return Result.Failure<OrderDto>(Error.Conflict("The order has been decided already."));
        }

        db.ChangeTracker.Clear();
        var activated = await ActivateAsync(order.TenantId, plan, order.Months, trial: false, ct);
        if (activated.IsFailure)
        {
            await db.Orders.Where(o => o.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Pending).SetProperty(o => o.DecidedByUserId, (Guid?)null)
                    .SetProperty(o => o.DecidedAtUtc, (DateTimeOffset?)null).SetProperty(o => o.DecisionNote, (string?)null), ct);
            return Result.Failure<OrderDto>(activated.Error);
        }

        await IssueInvoiceAsync(order, activated.Value!.ValidUntil, paidBy, ct);
        return Result.Success(await ToDtoAsync(await db.Orders.AsNoTracking().FirstAsync(o => o.Id == id, ct), ct));
    }

    // ---- payment (sandbox) and invoices

    public async Task<PublicPlansDto> PublicAsync(CancellationToken ct) =>
        new(await ListAsync(false, ct), TaxPercent, string.IsNullOrWhiteSpace(configuration["Plans:Contact"]) ? null : configuration["Plans:Contact"]!.Trim());

    public const int MaxOpenLeads = 500;

    public async Task<Result> CreateLeadAsync(CreateLeadRequest request, CancellationToken ct)
    {
        static string Clean(string? v, int max) => (v ?? string.Empty).Trim() is var t && t.Length > max ? t[..max] : (v ?? string.Empty).Trim();
        var organization = Clean(request.Organization, 150);
        var contact = Clean(request.ContactName, 100);
        var phone = Clean(request.Phone, 30);
        var email = Clean(request.Email, 150);
        var digits = phone.Count(char.IsDigit);
        if (organization.Length < 2 || contact.Length < 2 || digits < 7 || phone.Any(c => !(char.IsDigit(c) || c is '+' or '-' or ' ' or '(' or ')')))
        {
            return Result.Failure(Error.Validation("Organization name, contact name and a phone number are required."));
        }

        if (email.Length > 0 && !(email.Contains('@') && email.Contains('.')))
        {
            return Result.Failure(Error.Validation("The e-mail address is not valid."));
        }

        var code = Clean(request.PlanCode, 50).ToLowerInvariant();
        if (code.Length > 0 && !await db.Plans.AnyAsync(p => p.Code == code && p.IsPublic && p.IsActive, ct))
        {
            return Result.Failure(Error.Validation("Plan not found."));
        }

        if (await db.Leads.CountAsync(l => !l.Handled, ct) >= MaxOpenLeads)
        {
            return Result.Failure(Error.Conflict("Too many requests are waiting; try again later."));
        }

        db.Leads.Add(new PlanLead
        {
            Id = Guid.NewGuid(), Organization = organization, ContactName = contact, Phone = phone, Email = email.Length == 0 ? null : email,
            PlanCode = code.Length == 0 ? null : code, WantsTrial = request.WantsTrial,
            Note = string.IsNullOrWhiteSpace(request.Note) ? null : Clean(request.Note, 500), CreatedAtUtc = clock.GetUtcNow(),
        });
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<IReadOnlyList<LeadDto>> ListLeadsAsync(CancellationToken ct)
    {
        var rows = await db.Leads.AsNoTracking().ToListAsync(ct);
        return rows.OrderBy(l => l.Handled).ThenByDescending(l => l.CreatedAtUtc).Take(200)
            .Select(l => new LeadDto(l.Id, l.Organization, l.ContactName, l.Phone, l.Email, l.PlanCode, l.WantsTrial, l.Note, l.CreatedAtUtc, l.Handled)).ToList();
    }

    public async Task<Result> SetLeadHandledAsync(Guid id, bool handled, CancellationToken ct) =>
        await db.Leads.Where(l => l.Id == id).ExecuteUpdateAsync(s => s.SetProperty(l => l.Handled, handled), ct) == 0
            ? Result.Failure(Error.NotFound("Request not found."))
            : Result.Success();

    public bool SandboxEnabled => string.Equals(configuration["Plans:Gateway"], "Sandbox", StringComparison.OrdinalIgnoreCase);

    public async Task<Result<PaymentDto>> StartPaymentAsync(Guid tenantId, Guid userId, Guid orderId, CancellationToken ct)
    {
        if (!SandboxEnabled)
        {
            return Result.Failure<PaymentDto>(Error.Conflict("Online payment is not set up; the seller approves the order after payment."));
        }

        var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId && o.TenantId == tenantId, ct);
        if (order is null)
        {
            return Result.Failure<PaymentDto>(Error.NotFound("Order not found."));
        }

        if (order.Status != OrderStatus.Pending)
        {
            return Result.Failure<PaymentDto>(Error.Conflict("The order has been decided already."));
        }

        var payment = new PlanPayment
        {
            Id = Guid.NewGuid(), OrderId = order.Id, TenantId = tenantId, Amount = order.Total, Gateway = "sandbox",
            Status = PaymentStatus.Started, StartedByUserId = userId, CreatedAtUtc = clock.GetUtcNow(),
        };
        db.Payments.Add(payment);
        await db.SaveChangesAsync(ct);
        return Result.Success(new PaymentDto(payment.Id, payment.OrderId, payment.Amount, payment.Gateway, payment.Status.ToString()));
    }

    public async Task<Result<OrderDto>> CompleteSandboxPaymentAsync(Guid tenantId, Guid paymentId, bool success, CancellationToken ct)
    {
        if (!SandboxEnabled)
        {
            return Result.Failure<OrderDto>(Error.Conflict("Online payment is not set up."));
        }

        var payment = await db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.Id == paymentId && p.TenantId == tenantId, ct);
        if (payment is null)
        {
            return Result.Failure<OrderDto>(Error.NotFound("Payment not found."));
        }

        // A payment is finished once.
        var now = clock.GetUtcNow();
        var finished = await db.Payments.Where(p => p.Id == paymentId && p.Status == PaymentStatus.Started)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, success ? PaymentStatus.Succeeded : PaymentStatus.Failed).SetProperty(p => p.CompletedAtUtc, now), ct);
        if (finished == 0)
        {
            return Result.Failure<OrderDto>(Error.Conflict("This payment is finished already."));
        }

        var order = await db.Orders.AsNoTracking().FirstAsync(o => o.Id == payment.OrderId, ct);
        if (!success)
        {
            return Result.Failure<OrderDto>(Error.Validation("The payment was not completed; the order is still open."));
        }

        var plan = await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Id == order.PlanId, ct);
        var result = plan is null
            ? Result.Failure<OrderDto>(Error.Conflict("The plan of this order no longer exists."))
            : await TakeAndActivateAsync(order, plan, null, "پرداخت آنلاین", "online", ct);
        if (result.IsFailure)
        {
            // The money was not used: the attempt does not count as paid.
            await db.Payments.Where(p => p.Id == paymentId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, PaymentStatus.Failed), ct);
        }

        return result;
    }

    private async Task IssueInvoiceAsync(PlanOrder order, DateOnly? validUntil, string paidBy, CancellationToken ct)
    {
        if (await db.Invoices.AnyAsync(i => i.OrderId == order.Id, ct))
        {
            return;
        }

        var issued = clock.GetUtcNow();
        var end = validUntil ?? Today;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var year = issued.Year;
            var count = await db.Invoices.CountAsync(i => i.Number.StartsWith("INV-" + year + "-"), ct);
            db.Invoices.Add(new PlanInvoice
            {
                Id = Guid.NewGuid(), Number = $"INV-{year}-{count + 1 + attempt:D5}", OrderId = order.Id, TenantId = order.TenantId, PlanName = order.PlanName,
                Months = order.Months, PeriodStart = end.AddMonths(-order.Months).AddDays(1), PeriodEnd = end, Subtotal = order.Subtotal, Credit = order.Credit,
                TaxPercent = order.TaxPercent, Tax = order.Tax, Total = order.Total, PaidBy = paidBy, IssuedAtUtc = issued,
            });
            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateException)
            {
                // A second invoice for the same order, or the same number taken at the same moment.
                db.ChangeTracker.Clear();
                if (await db.Invoices.AnyAsync(i => i.OrderId == order.Id, ct))
                {
                    return;
                }
            }
        }
    }

    public async Task<IReadOnlyList<InvoiceDto>> ListInvoicesAsync(Guid? tenantId, CancellationToken ct)
    {
        var rows = await db.Invoices.AsNoTracking().Where(i => tenantId == null || i.TenantId == tenantId).ToListAsync(ct);
        return rows.OrderByDescending(i => i.IssuedAtUtc).Take(200).Select(i => new InvoiceDto(i.Id, i.Number, i.OrderId, i.TenantId, i.PlanName, i.Months,
            i.PeriodStart, i.PeriodEnd, i.Subtotal, i.Credit, i.TaxPercent, i.Tax, i.Total, i.PaidBy, i.IssuedAtUtc)).ToList();
    }

    public async Task<Result<OrderDto>> RejectOrderAsync(Guid staffUserId, Guid id, DecideOrderRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Note) || request.Note.Length > 500)
        {
            return Result.Failure<OrderDto>(Error.Validation("Say why the order is rejected (at most 500 characters)."));
        }

        if (!await db.Orders.AnyAsync(o => o.Id == id, ct))
        {
            return Result.Failure<OrderDto>(Error.NotFound("Order not found."));
        }

        var now = clock.GetUtcNow();
        var note = request.Note.Trim();
        var changed = await db.Orders.Where(o => o.Id == id && o.Status == OrderStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Rejected).SetProperty(o => o.DecidedByUserId, staffUserId)
                .SetProperty(o => o.DecidedAtUtc, now).SetProperty(o => o.DecisionNote, note), ct);
        return changed == 0
            ? Result.Failure<OrderDto>(Error.Conflict("The order has been decided already."))
            : Result.Success(await ToDtoAsync(await db.Orders.AsNoTracking().FirstAsync(o => o.Id == id, ct), ct));
    }

    private async Task<OrderDto> ToDtoAsync(PlanOrder order, CancellationToken ct) => (await ToDtosAsync([order], ct))[0];

    private async Task<IReadOnlyList<OrderDto>> ToDtosAsync(IReadOnlyList<PlanOrder> orders, CancellationToken ct)
    {
        var names = await membership.NamesAsync(orders.Select(o => o.RequestedByUserId).Distinct().ToList(), ct);
        return orders.Select(o => new OrderDto(o.Id, o.TenantId, o.PlanCode, o.PlanName, o.Months, o.Subtotal, o.Credit, o.TaxPercent, o.Tax, o.Total, o.Reference,
            o.Status.ToString(), o.RequestedByUserId, names.GetValueOrDefault(o.RequestedByUserId), o.CreatedAtUtc, o.DecidedAtUtc, o.DecisionNote)).ToList();
    }
}
