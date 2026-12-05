using System.Security.Cryptography;
using System.Text;
using Nexus.TaskManagement.Domain;
using NexusCore.Application.Editions;

namespace Nexus.TaskManagement.Application;

/// <summary>
/// The «در انتظار» (pending) status: the work cannot go on because something outside it is in the way - the task's
/// blocker («مانع»). It is a status definition of its own category, <see cref="TaskItemStatus.Paused"/>, so everything that
/// treats a paused task (SLA clock stops, not "overdue", not reminded, not handed off, not in the in-progress limit) holds
/// for it without a change. It exists only where <see cref="CommercialFeature.CustomStatuses"/> is on, is created on first
/// use with an id derived from the tenant (so no new column is needed), may be renamed and recoloured but not deleted,
/// deactivated or moved to another category.
///
/// The link with the blocker: a task is pending exactly while it has a blocker. Registering a blocker on a task that is
/// not started or under way makes it pending; clearing the blocker (or moving the task to any other status) ends it;
/// moving a task to pending needs a blocker to be registered first.
/// </summary>
public static class PendingStatus
{
    public const string DefaultName = "در انتظار";
    public const string DefaultColor = "#f59e0b";
    public const int SortOrder = 50;

    /// <summary>The same id for a tenant every time.</summary>
    public static Guid IdFor(Guid tenantId)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes($"task-status:pending:{tenantId:N}"));
        return new Guid(hash);
    }

    public static bool IsPending(TaskItem task) => task.CustomStatusId is { } id && id == IdFor(task.TenantId);

    public static bool IsPending(TaskStatusDefinition status) => status.Id == IdFor(status.TenantId);

    public static bool Enabled(IEditionFeatures? features) => features?.IsEnabled(CommercialFeature.CustomStatuses) ?? false;

    /// <summary>The tenant's pending status, created when it is not there yet.</summary>
    public static async Task<TaskStatusDefinition> EnsureAsync(
        ITaskStatusRepository repository, ITaskManagementUnitOfWork unitOfWork, Guid tenantId, CancellationToken cancellationToken)
    {
        var id = IdFor(tenantId);
        if (await repository.GetByIdAsync(tenantId, id, cancellationToken) is { } existing)
        {
            return existing;
        }

        // The name may be taken by a status someone made with it before: it is then theirs, and ours gets a suffix.
        var name = await repository.GetByNameAsync(tenantId, DefaultName, cancellationToken) is null ? DefaultName : $"{DefaultName} (سیستمی)";
        var status = new TaskStatusDefinition(id, tenantId, name, TaskItemStatus.Paused, DefaultColor, SortOrder);
        await repository.AddAsync(status, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return status;
    }
}
