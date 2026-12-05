using Nexus.TaskManagement.Application;
using Nexus.TaskManagement.Domain;
using NexusCore.Application.Identity.Interfaces;

namespace Nexus.Integrations.Plans;

/// <summary>What the plans need of an organization's membership (limits, usage), for any organization - not only the signed-in one.</summary>
public interface ITenantMembershipGateway
{
    Task<(int ActiveUsers, long StorageBytes)> UsageAsync(Guid tenantId, CancellationToken ct);

    /// <summary>Writes the organization's plan limits and end date into its membership (the user and file limits read them).</summary>
    Task SetAsync(Guid tenantId, string planName, int? maxUsers, int? maxStorageMb, DateOnly validFrom, DateOnly? validUntil, string notes, CancellationToken ct);

    Task<IReadOnlyDictionary<Guid, string>> NamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct);
}

public sealed class TenantMembershipGateway(IMembershipRepository members, IUserDirectory users, ITaskManagementUnitOfWork unitOfWork) : ITenantMembershipGateway
{
    public async Task<(int ActiveUsers, long StorageBytes)> UsageAsync(Guid tenantId, CancellationToken ct) =>
        (await users.CountBillableUsersAsync(tenantId, ct), await members.StorageBytesAsync(tenantId, ct));

    public async Task SetAsync(Guid tenantId, string planName, int? maxUsers, int? maxStorageMb, DateOnly validFrom, DateOnly? validUntil, string notes, CancellationToken ct)
    {
        var membership = await members.GetAsync(tenantId, ct);
        if (membership is null)
        {
            await members.AddAsync(new TenantMembership(tenantId, planName, maxUsers, maxStorageMb, validFrom, validUntil, notes), ct);
        }
        else
        {
            membership.Set(planName, maxUsers, maxStorageMb, validFrom, validUntil, notes);
        }

        await unitOfWork.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyDictionary<Guid, string>> NamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct) =>
        userIds.Count == 0 ? new Dictionary<Guid, string>() : (await users.GetUsersAsync(userIds, ct)).ToDictionary(u => u.Id, u => u.DisplayName);
}
