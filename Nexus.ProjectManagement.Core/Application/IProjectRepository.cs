using Nexus.ProjectManagement.Core.Application.Dtos;
using Nexus.ProjectManagement.Core.Domain;
using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.Core.Application;

public interface IProjectRepository
{
    Task<Project?> GetByIdAsync(Guid id, CancellationToken cancellationToken);
    Task<PagedResult<Project>> ListAsync(ListProjectsRequest request, CancellationToken cancellationToken);
    Task<bool> CodeExistsAsync(Guid tenantId, string code, Guid? excludeId, CancellationToken cancellationToken);
    Task AddAsync(Project project, CancellationToken cancellationToken);

    /// <summary>Whether another project of the tenant already has this name (ignoring case). A repository written before this existed says no.</summary>
    Task<bool> NameExistsAsync(Guid tenantId, string name, Guid? excludeId, CancellationToken cancellationToken) => Task.FromResult(false);

    /// <summary>The next free automatic project code for the tenant ("P0001", "P0002"...), or null when this repository does not generate them.</summary>
    Task<string?> NextCodeAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    /// <summary>
    /// The dashboard's numbers: how many projects the scope sees, by work status and approval status - counted by the database, no project
    /// is loaded. A repository written before this existed reports it as unsupported.
    /// </summary>
    Task<IReadOnlyList<ProjectStatusCount>> CountByStatusAsync(ProjectVisibilityScope scope, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This project repository cannot count projects by status.");

    /// <summary>
    /// The projects the scope sees that run on <paramref name="day"/> (it lies between their start and end; a missing end or start leaves
    /// that side open; with neither, the project belongs to no day), newest first, at most <paramref name="take"/> of them plus how many
    /// there are in all. Filtered and projected by the database.
    /// </summary>
    Task<ProjectsOnDay> ListRunningOnAsync(ProjectVisibilityScope scope, DateOnly day, int take, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This project repository cannot list the projects of a day.");

    /// <summary>The projects the scope sees (archived ones left out) as list lines, newest first - projected and not tracked by the database layer.</summary>
    Task<IReadOnlyList<ProjectOverviewRow>> ListOverviewAsync(ProjectVisibilityScope scope, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This project repository cannot list the portfolio overview.");

    /// <summary>How many of the projects the scope sees are overdue: approved, not completed or archived, and ended before <paramref name="today"/>.</summary>
    Task<int> CountOverdueAsync(ProjectVisibilityScope scope, DateOnly today, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This project repository cannot count overdue projects.");

    /// <summary>Which of these projects (inside the organization) are approved: one query, ids only. A repository written before this existed asks one project at a time.</summary>
    async Task<IReadOnlySet<Guid>> ListApprovedIdsAsync(Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken)
    {
        var approved = new HashSet<Guid>();
        foreach (var id in projectIds)
        {
            if (await GetByIdAsync(id, cancellationToken) is { } project && project.TenantId == tenantId && project.ApprovalStatus == NexusCore.Application.Approvals.ApprovalStatus.Approved)
            {
                approved.Add(id);
            }
        }

        return approved;
    }

    /// <summary>The ids of the projects the scope sees that are waiting for approval.</summary>
    Task<IReadOnlyList<Guid>> ListPendingIdsAsync(ProjectVisibilityScope scope, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This project repository cannot list pending projects.");

    /// <summary>The projects with these ids (inside the caller's organization), loaded together. A repository written before this existed loads them one by one.</summary>
    async Task<IReadOnlyList<Project>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var found = new List<Project>();
        foreach (var id in ids)
        {
            if (await GetByIdAsync(id, cancellationToken) is { } project)
            {
                found.Add(project);
            }
        }

        return found;
    }

    /// <summary>Deletes the project row. A repository written before deletion existed need not implement it (deleting then reports as unsupported).</summary>
    Task RemoveAsync(Project project, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This project repository does not support deleting projects.");
}
