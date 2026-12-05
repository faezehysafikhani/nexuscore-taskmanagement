using NexusCore.Application.Editions;

namespace Nexus.TaskManagement.Application;

/// <summary>
/// «در انتظار» (<see cref="Domain.TaskItemStatus.Pending"/>): the work cannot go on because something outside it is in the way -
/// the task's blocker («مانع»). Held like a paused task. It exists only where <see cref="CommercialFeature.PendingStatus"/> is on.
///
/// The link with the blocker: a task is pending exactly while it has a blocker. Registering a blocker on a task that is not
/// started or under way makes it pending; clearing the blocker (or moving the task to any other status) ends it; moving a task
/// to pending needs a blocker to be registered first.
/// </summary>
public static class PendingStatus
{
    public static bool Enabled(IEditionFeatures? features) => features?.IsEnabled(CommercialFeature.PendingStatus) ?? false;
}
