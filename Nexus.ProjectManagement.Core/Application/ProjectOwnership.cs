using Nexus.ProjectManagement.Core.Permissions;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.Core.Application;

/// <summary>
/// Who may change what belongs to a project (its risks, stakeholders, documents ...), beyond holding the module's permission.
/// <see cref="CheckManageAsync"/>: the project's manager or owner, or someone holding <c>Projects.ManageAll</c> (the rule that
/// already guards editing the project itself). <see cref="CheckContributeAsync"/>: those, and the members of the project's team.
/// Both answer null when allowed and <see cref="ProjectErrors.Forbidden"/> when not, and answer null always while
/// <see cref="ProjectOptions.EnforceOwnership"/> is off (the default), with no signed-in user (a background job), or for a project
/// that does not exist (the caller answers "not found" itself).
/// </summary>
public interface IProjectOwnershipAuthorizer
{
    Task<Error?> CheckManageAsync(Guid projectId, CancellationToken cancellationToken);

    Task<Error?> CheckContributeAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>Changing, deleting or sending an item that already exists: the project's manager, owner or an administrator, or the
    /// team member who created it. Another member's item is refused.</summary>
    Task<Error?> CheckModifyAsync(Guid projectId, Guid? createdByUserId, CancellationToken cancellationToken);

    /// <summary>Drops the drafts (items not yet sent for approval) that belong to someone else, unless the caller manages the project.</summary>
    Task<IReadOnlyList<T>> HideOthersDraftsAsync<T>(
        IReadOnlyList<T> items, Func<T, Guid> projectOf, Func<T, bool> isDraft, Func<T, Guid?> createdBy, CancellationToken cancellationToken);

    /// <summary>Whether <paramref name="userId"/> may be named responsible on the project: its manager, owner or a team member.</summary>
    Task<Error?> CheckResponsibleAsync(Guid projectId, Guid? userId, CancellationToken cancellationToken);
}

public sealed class ProjectOwnershipAuthorizer(
    IProjectRepository projects,
    ICurrentUserContext currentUser,
    ProjectOptions? options = null,
    IProjectMembershipReader? membership = null) : IProjectOwnershipAuthorizer
{
    public Task<Error?> CheckManageAsync(Guid projectId, CancellationToken cancellationToken) => CheckAsync(projectId, includeTeam: false, cancellationToken);

    public Task<Error?> CheckContributeAsync(Guid projectId, CancellationToken cancellationToken) => CheckAsync(projectId, includeTeam: true, cancellationToken);

    public async Task<Error?> CheckModifyAsync(Guid projectId, Guid? createdByUserId, CancellationToken cancellationToken)
    {
        if (options?.EnforceOwnership != true || currentUser.UserId is not { } userId)
        {
            return null;
        }

        // The creator may always change their own item (they passed the contribute check to make it); anyone else needs to manage.
        if (createdByUserId == userId)
        {
            return await CheckAsync(projectId, includeTeam: true, cancellationToken);
        }

        return await CheckAsync(projectId, includeTeam: false, cancellationToken);
    }

    public async Task<IReadOnlyList<T>> HideOthersDraftsAsync<T>(
        IReadOnlyList<T> items, Func<T, Guid> projectOf, Func<T, bool> isDraft, Func<T, Guid?> createdBy, CancellationToken cancellationToken)
    {
        if (options?.EnforceOwnership != true || currentUser.UserId is not { } userId)
        {
            return items;
        }

        var managesProject = new Dictionary<Guid, bool>();
        var visible = new List<T>(items.Count);
        foreach (var item in items)
        {
            if (!isDraft(item) || createdBy(item) == userId)
            {
                visible.Add(item);
                continue;
            }

            var project = projectOf(item);
            if (!managesProject.TryGetValue(project, out var manages))
            {
                manages = await CheckAsync(project, includeTeam: false, cancellationToken) is null;
                managesProject[project] = manages;
            }

            if (manages)
            {
                visible.Add(item);
            }
        }

        return visible;
    }

    public async Task<Error?> CheckResponsibleAsync(Guid projectId, Guid? userId, CancellationToken cancellationToken)
    {
        if (options?.EnforceOwnership != true || userId is not { } person)
        {
            return null;
        }

        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        if (project is null || person == project.ManagerUserId || person == project.OwnerUserId || membership is null
            || (await membership.ListProjectIdsForUserAsync(project.TenantId, person, cancellationToken)).Contains(projectId))
        {
            return null;
        }

        return Error.Validation("مسئول انتخاب‌شده عضو تیم این پروژه نیست.");
    }

    private async Task<Error?> CheckAsync(Guid projectId, bool includeTeam, CancellationToken cancellationToken)
    {
        if (options?.EnforceOwnership != true || currentUser.UserId is not { } userId)
        {
            return null;
        }

        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        if (project is null)
        {
            return null;
        }

        if (userId == project.ManagerUserId || userId == project.OwnerUserId || currentUser.HasPermission(ProjectPermissions.ManageAll))
        {
            return null;
        }

        if (includeTeam && membership is not null
            && (await membership.ListProjectIdsForUserAsync(project.TenantId, userId, cancellationToken)).Contains(projectId))
        {
            return null;
        }

        return ProjectErrors.Forbidden;
    }
}

/// <summary>Lets a service hold the authorizer as optional: none means no rule.</summary>
public static class ProjectOwnershipExtensions
{
    public static Task<Error?> ManageAsync(this IProjectOwnershipAuthorizer? authorizer, Guid projectId, CancellationToken cancellationToken) =>
        authorizer is null ? Task.FromResult<Error?>(null) : authorizer.CheckManageAsync(projectId, cancellationToken);

    public static Task<Error?> ContributeAsync(this IProjectOwnershipAuthorizer? authorizer, Guid projectId, CancellationToken cancellationToken) =>
        authorizer is null ? Task.FromResult<Error?>(null) : authorizer.CheckContributeAsync(projectId, cancellationToken);

    public static Task<Error?> ModifyAsync(this IProjectOwnershipAuthorizer? authorizer, Guid projectId, Guid? createdByUserId, CancellationToken cancellationToken) =>
        authorizer is null ? Task.FromResult<Error?>(null) : authorizer.CheckModifyAsync(projectId, createdByUserId, cancellationToken);

    public static Task<IReadOnlyList<T>> VisibleAsync<T>(
        this IProjectOwnershipAuthorizer? authorizer, IReadOnlyList<T> items, Func<T, Guid> projectOf, Func<T, bool> isDraft, Func<T, Guid?> createdBy, CancellationToken cancellationToken) =>
        authorizer is null ? Task.FromResult(items) : authorizer.HideOthersDraftsAsync(items, projectOf, isDraft, createdBy, cancellationToken);

    public static Task<Error?> ResponsibleAsync(this IProjectOwnershipAuthorizer? authorizer, Guid projectId, Guid? userId, CancellationToken cancellationToken) =>
        authorizer is null ? Task.FromResult<Error?>(null) : authorizer.CheckResponsibleAsync(projectId, userId, cancellationToken);
}
