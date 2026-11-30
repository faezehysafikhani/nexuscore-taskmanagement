namespace Nexus.ProjectManagement.Core.Application;

/// <summary>
/// How a module that hands out work (Waterfall activities, Agile tasks, actions ...) tells Core how many of a user's items need their
/// attention in the task centre, without Core knowing the module: each installed module registers one, and the menu's task-centre number
/// is their sum. An item counts when it is new or overdue and no request about it is waiting for approval (what the task centre shows).
/// </summary>
public interface ITaskCenterCountSource
{
    Task<int> CountAsync(Guid tenantId, Guid userId, DateOnly today, CancellationToken cancellationToken);
}

/// <summary>The number shown on the task centre's menu item.</summary>
public sealed record TaskCenterCountDto(int Count);
