using NexusCore.SharedKernel.Results;

namespace NexusCore.Application.Identity.Permissions;

/// <summary>
/// Optional: checks that the person made responsible for an item (an activity, a task) of a project may be - when the host decides
/// project roles, only someone on the project (owner, manager or team member). With none registered anyone can be chosen, as before.
/// </summary>
public interface IItemResponsibleValidator
{
    Task<Error?> CheckAsync(Guid projectId, Guid? responsibleUserId, CancellationToken cancellationToken);
}
