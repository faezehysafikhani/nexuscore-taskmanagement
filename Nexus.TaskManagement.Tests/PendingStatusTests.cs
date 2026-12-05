using Nexus.TaskManagement.Application;
using Nexus.TaskManagement.Domain;
using NexusCore.Application.Editions;

namespace Nexus.TaskManagement.Tests;

/// <summary>The «در انتظار» status and its link with the blocker, without a database (the rules that decide are plain code).</summary>
public sealed class PendingStatusTests
{
    private sealed class Features(params string[] on) : IEditionFeatures
    {
        public bool IsEnabled(string feature) => on.Contains(feature);
    }

    private static TaskItem NewTask() => new(Guid.NewGuid(), Guid.NewGuid(), "Work", new DateOnly(2026, 3, 1), TaskPriority.Medium, false, Guid.NewGuid());

    [Fact]
    public void ItIsOnlyAvailableWhereItsFeatureIsOn()
    {
        Assert.False(PendingStatus.Enabled(null));
        Assert.False(PendingStatus.Enabled(new Features(CommercialFeature.CustomStatuses)));
        Assert.True(PendingStatus.Enabled(new Features(CommercialFeature.PendingStatus)));
        Assert.Contains(CommercialFeature.PendingStatus, CommercialFeature.All);
    }

    [Fact]
    public async Task MovingToPendingNeedsABlocker()
    {
        var task = NewTask();
        Assert.NotNull(await TaskPlanningRules.CheckAsync(null!, task, TaskItemStatus.Pending, null, default));

        task.SetBlockedReason("منتظر تأمین‌کننده");
        // With a blocker nothing else applies to a pending move, so the repository is never read.
        Assert.Null(await TaskPlanningRules.CheckAsync(null!, task, TaskItemStatus.Pending, null, default));

        // The other held status is not held to it.
        task.SetBlockedReason(null);
        Assert.Null(await TaskPlanningRules.CheckAsync(null!, task, TaskItemStatus.Paused, null, default));
    }

    [Fact]
    public void ThePendingTaskIsHeldLikeAPausedOne_TheSlaClockStopsAndRunsOnAgain()
    {
        Assert.True(TaskItem.IsHeldStatus(TaskItemStatus.Pending));
        Assert.True(TaskItem.IsHeldStatus(TaskItemStatus.Paused));
        Assert.False(TaskItem.IsHeldStatus(TaskItemStatus.InProgress));

        var task = NewTask();
        var start = new DateTimeOffset(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);
        var due = start.AddHours(10);
        task.StartSla(due);
        task.ChangeStatus(TaskItemStatus.Pending, start.AddHours(1));
        Assert.NotNull(task.SlaPausedAtUtc);
        task.ChangeStatus(TaskItemStatus.InProgress, start.AddHours(4));
        Assert.Null(task.SlaPausedAtUtc);
        Assert.Equal(due.AddHours(3), task.SlaDueAtUtc);
    }
}
