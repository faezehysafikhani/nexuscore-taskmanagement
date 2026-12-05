using Microsoft.EntityFrameworkCore;
using Nexus.TaskManagement.Application;
using Nexus.TaskManagement.Application.Dtos;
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

/// <summary>Give the organization a plan for <see cref="Months"/> months, or the 14-day trial.</summary>
public sealed record AssignPlanRequest(string PlanCode, int? Months = null, bool Trial = false);

public interface IPlanService
{
    Task<IReadOnlyList<PlanDto>> ListAsync(bool includeHidden, CancellationToken ct);
    Task<Result<PlanDto>> SaveAsync(Guid? id, SavePlanRequest request, CancellationToken ct);
    Task<SubscriptionDto> GetSubscriptionAsync(Guid tenantId, CancellationToken ct);
    Task<Result<SubscriptionDto>> AssignAsync(Guid tenantId, AssignPlanRequest request, CancellationToken ct);
}

public sealed partial class PlanService(PlansDbContext db, IMembershipService membership, PlanStateStore store, TimeProvider clock) : IPlanService
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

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

    public async Task<Result<SubscriptionDto>> AssignAsync(Guid tenantId, AssignPlanRequest request, CancellationToken ct)
    {
        var today = Today;
        var code = request.Trial ? PlansSchema.TrialCode : (request.PlanCode ?? string.Empty).Trim().ToLowerInvariant();
        var plan = await db.Plans.FirstOrDefaultAsync(p => p.Code == code, ct);
        if (plan is null || (!request.Trial && !plan.IsActive))
        {
            return Result.Failure<SubscriptionDto>(Error.NotFound("Plan not found."));
        }

        if (request.Trial && plan.Code != PlansSchema.TrialCode)
        {
            return Result.Failure<SubscriptionDto>(Error.NotFound("The trial plan is not set up."));
        }

        if (!request.Trial && plan.Code == PlansSchema.TrialCode)
        {
            return Result.Failure<SubscriptionDto>(Error.Validation("The trial plan is started as a trial."));
        }

        var months = request.Months ?? 1;
        if (!request.Trial && months is < 1 or > 60)
        {
            return Result.Failure<SubscriptionDto>(Error.Validation("A plan is bought for 1 to 60 months."));
        }

        var current = await db.Subscriptions.FirstOrDefaultAsync(s => s.TenantId == tenantId, ct);
        if (request.Trial && current?.TrialUsedOn is not null)
        {
            return Result.Failure<SubscriptionDto>(Error.Conflict("This organization has had its trial already."));
        }

        // Moving to a smaller plan only when what the organization uses fits in it.
        var usage = (await membership.GetAsync(ct)).Value?.Usage;
        if (usage is not null)
        {
            if (plan.MaxUsers is { } maxUsers && usage.ActiveUsers > maxUsers)
            {
                return Result.Failure<SubscriptionDto>(Error.Conflict($"The organization has {usage.ActiveUsers} users, more than this plan's {maxUsers}; deactivate some first."));
            }

            if (plan.MaxStorageMb is { } maxMb && usage.StorageBytes > maxMb * 1024L * 1024L)
            {
                return Result.Failure<SubscriptionDto>(Error.Conflict("The organization uses more file space than this plan allows; delete some files first."));
            }
        }

        // A renewal of the same plan continues from where it ends; anything else starts today.
        var start = today;
        var renewal = false;
        if (!request.Trial && current is { IsTrial: false, ValidUntil: { } until } && current.PlanId == plan.Id && until >= today)
        {
            start = until.AddDays(1);
            renewal = true;
        }

        var validUntil = request.Trial ? today.AddDays(PlanAccess.TrialDays - 1) : start.AddMonths(months).AddDays(-1);

        // The limits and the end date go to the organization's membership, which the user and file limits already read; its end
        // is the end of the grace days, so those still work until then.
        var set = await membership.SetAsync(new SetMembershipRequest(
            plan.Name, plan.MaxUsers, plan.MaxStorageMb, renewal ? current!.StartsOn : today, validUntil.AddDays(PlanAccess.GraceDays),
            $"plan:{plan.Code}"), ct);
        if (set.IsFailure)
        {
            return Result.Failure<SubscriptionDto>(set.Error);
        }

        if (current is null)
        {
            current = new Subscription { TenantId = tenantId };
            db.Subscriptions.Add(current);
        }

        current.PlanId = plan.Id;
        current.StartsOn = renewal ? current.StartsOn : today;
        current.ValidUntil = validUntil;
        current.IsTrial = request.Trial;
        current.TrialUsedOn = request.Trial ? today : current.TrialUsedOn;
        current.UpdatedAtUtc = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        store.Invalidate(tenantId);
        return Result.Success(await GetSubscriptionAsync(tenantId, ct));
    }
}
