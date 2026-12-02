using Nexus.ProjectManagement.Agile.Domain;

namespace Nexus.ProjectManagement.Agile.Application;

public interface IAgileTaskRepository
{
    Task<AgileTask?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>sprintNumber null returns the whole board (all sprints); pass a value for the
    /// "Sprint View" - board scoped to one sprint.</summary>
    Task<IReadOnlyList<AgileTask>> ListByProjectAsync(Guid projectId, int? sprintNumber, CancellationToken cancellationToken);

    /// <summary>Several tasks by id; ids that do not exist are simply absent from the result.</summary>
    Task<IReadOnlyList<AgileTask>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>The tasks a user is responsible for, across projects. A repository written before this existed reports it as unsupported.</summary>
    Task<IReadOnlyList<AgileTask>> ListAssignedAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This task repository cannot list a user's tasks.");

    /// <summary>
    /// Only the (id, project) of the user's tasks that are new (to do) or overdue (past their due date, not done) - chosen by the database,
    /// nothing tracked. The default asks <see cref="ListAssignedAsync"/> and filters here.
    /// </summary>
    async Task<IReadOnlyList<(Guid Id, Guid ProjectId)>> ListDueAsync(Guid tenantId, Guid userId, DateOnly today, CancellationToken cancellationToken) =>
        (await ListAssignedAsync(tenantId, userId, cancellationToken))
            .Where(task => task.Status == AgileTaskStatus.ToDo || (task.DueDate < today && task.Status != AgileTaskStatus.Done))
            .Select(task => (task.Id, task.ProjectId)).ToList();

    Task AddAsync(AgileTask task, CancellationToken cancellationToken);
    Task RemoveAsync(AgileTask task, CancellationToken cancellationToken);
}
