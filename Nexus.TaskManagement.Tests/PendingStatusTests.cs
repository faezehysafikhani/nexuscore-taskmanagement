using Nexus.TaskManagement.Application;
using Nexus.TaskManagement.Application.Dtos;
using Nexus.TaskManagement.Domain;
using NexusCore.Application.Editions;
using NexusCore.SharedKernel.Interfaces;

namespace Nexus.TaskManagement.Tests;

/// <summary>The «در انتظار» status and its link with the blocker, without a database (the rules that decide are plain code).</summary>
public sealed class PendingStatusTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private sealed class Features(bool on) : IEditionFeatures
    {
        public bool IsEnabled(string feature) => on && feature == CommercialFeature.CustomStatuses;
    }

    private sealed class Repo : ITaskStatusRepository
    {
        public readonly List<TaskStatusDefinition> Items = [];
        public Task<TaskStatusDefinition?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct) => Task.FromResult(Items.FirstOrDefault(s => s.TenantId == tenantId && s.Id == id));
        public Task<TaskStatusDefinition?> GetByNameAsync(Guid tenantId, string name, CancellationToken ct) => Task.FromResult(Items.FirstOrDefault(s => s.TenantId == tenantId && s.NormalizedName == name.Trim().ToUpperInvariant()));
        public Task<IReadOnlyList<TaskStatusDefinition>> ListAsync(Guid tenantId, CancellationToken ct) => Task.FromResult<IReadOnlyList<TaskStatusDefinition>>(Items.Where(s => s.TenantId == tenantId).ToList());
        public Task AddAsync(TaskStatusDefinition status, CancellationToken ct) { Items.Add(status); return Task.CompletedTask; }
        public Task RemoveAsync(TaskStatusDefinition status, CancellationToken ct) { Items.Remove(status); return Task.CompletedTask; }
    }

    private sealed class Uow : ITaskManagementUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class User : ICurrentUserContext
    {
        public Guid? UserId => Guid.NewGuid();
        public Guid? TenantId => Tenant;
        public string? Email => null;
        public string? IpAddress => null;
    }

    private static TaskStatusService Service(Repo repo, bool on) => new(repo, new Uow(), new User(), new Features(on));

    private static TaskItem NewTask(Guid tenant) => new(Guid.NewGuid(), tenant, "Work", new DateOnly(2026, 3, 1), TaskPriority.Medium, false, Guid.NewGuid());

    [Fact]
    public void TheIdIsStablePerTenantAndDiffersBetweenTenants()
    {
        Assert.Equal(PendingStatus.IdFor(Tenant), PendingStatus.IdFor(Tenant));
        Assert.NotEqual(PendingStatus.IdFor(Tenant), PendingStatus.IdFor(Guid.NewGuid()));
    }

    [Fact]
    public async Task ItExistsOnlyWhereCustomStatusesAreOn_AndIsListedOnceInThePausedCategory()
    {
        var off = new Repo();
        Assert.Empty((await Service(off, on: false).ListAsync(default)).Value!);

        var on = new Repo();
        var service = Service(on, on: true);
        await service.ListAsync(default);
        var list = (await service.ListAsync(default)).Value!;
        var pending = Assert.Single(list);
        Assert.Equal(PendingStatus.IdFor(Tenant), pending.Id);
        Assert.Equal(TaskItemStatus.Paused, pending.Category);
    }

    [Fact]
    public async Task ItCanBeRenamedButNotDeletedDeactivatedOrMovedToAnotherCategory()
    {
        var repo = new Repo();
        var service = Service(repo, on: true);
        var id = PendingStatus.IdFor(Tenant);
        await service.ListAsync(default);

        var updated = await service.UpdateAsync(id, new UpdateTaskStatusRequest("منتظر تأمین‌کننده", TaskItemStatus.Completed, "#112233", 7, false), default);
        Assert.True(updated.IsSuccess);
        Assert.Equal("منتظر تأمین‌کننده", updated.Value!.Name);
        Assert.Equal(TaskItemStatus.Paused, updated.Value.Category);
        Assert.True(updated.Value.IsActive);

        Assert.True((await service.DeleteAsync(id, default)).IsFailure);
        Assert.Single(repo.Items);
    }

    [Fact]
    public async Task MovingToPendingNeedsABlocker()
    {
        var task = NewTask(Tenant);
        var pending = PendingStatus.IdFor(Tenant);
        Assert.NotNull(await TaskPlanningRules.CheckAsync(null!, task, TaskItemStatus.Paused, null, default, pending));

        task.SetBlockedReason("منتظر تأمین‌کننده");
        // With a blocker the pending rule is satisfied (no other rule applies to a paused move, so the repository is never read).
        Assert.Null(await TaskPlanningRules.CheckAsync(null!, task, TaskItemStatus.Paused, null, default, pending));

        // Any other paused status is not held to it.
        task.SetBlockedReason(null);
        Assert.Null(await TaskPlanningRules.CheckAsync(null!, task, TaskItemStatus.Paused, null, default, Guid.NewGuid()));
    }

    [Fact]
    public void ATaskIsPendingOnlyWithThatStatus()
    {
        var task = NewTask(Tenant);
        Assert.False(PendingStatus.IsPending(task));
        task.ChangeCustomStatus(new TaskStatusDefinition(PendingStatus.IdFor(Tenant), Tenant, "x", TaskItemStatus.Paused, null, 0), DateTimeOffset.UtcNow);
        Assert.True(PendingStatus.IsPending(task));
        Assert.Equal(TaskItemStatus.Paused, task.Status);
    }
}
