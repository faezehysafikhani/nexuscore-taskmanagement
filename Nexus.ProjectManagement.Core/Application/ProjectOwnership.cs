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

    /// <summary>Whether <paramref name="userId"/> may be named responsible on the project: its manager, owner or a team member.</summary>
    Task<Error?> CheckResponsibleAsync(Guid projectId, Guid? userId, CancellationToken cancellationToken);

    /// <summary>
    /// Whether the signed-in user holds the project-scoped <paramref name="permission"/> in this project, as
    /// <see cref="IProjectPermissionResolver"/> decides. Null when allowed and <see cref="ProjectErrors.PermissionDenied"/> when not.
    /// Always null while no resolver is registered or with no signed-in user (a background job). Once a resolver is registered a
    /// project that does not exist, or that the person cannot see, is refused like any other project they hold nothing in: the check
    /// must fail closed, because the permission policy of such an endpoint does not look at the user's own grants.
    /// Independent of <see cref="ProjectOptions.EnforceOwnership"/>: once a
    /// resolver is installed it is the rule. The default answers null, so an implementation written before this existed is unchanged.
    /// </summary>
    Task<Error?> CheckPermissionAsync(Guid projectId, string permission, CancellationToken cancellationToken) => Task.FromResult<Error?>(null);
}

public sealed class ProjectOwnershipAuthorizer(
    IProjectRepository projects,
    ICurrentUserContext currentUser,
    ProjectOptions? options = null,
    IProjectMembershipReader? membership = null,
    IProjectPermissionResolver? permissionResolver = null) : IProjectOwnershipAuthorizer
{
    public Task<Error?> CheckManageAsync(Guid projectId, CancellationToken cancellationToken) => CheckAsync(projectId, includeTeam: false, cancellationToken);

    public Task<Error?> CheckContributeAsync(Guid projectId, CancellationToken cancellationToken) => CheckAsync(projectId, includeTeam: true, cancellationToken);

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

    public async Task<Error?> CheckPermissionAsync(Guid projectId, string permission, CancellationToken cancellationToken)
    {
        if (permissionResolver is null || currentUser.UserId is null)
        {
            return null;
        }

        // A project that does not exist - or that the person cannot see, such as another organization's - is a project they hold
        // nothing in: the resolver answers no for it. Allowing it here would let anyone signed in reach what they cannot even see.
        return await permissionResolver.HasAsync(projectId, permission, cancellationToken) ? null : ProjectErrors.PermissionDenied;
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

    public static Task<Error?> RequirePermissionAsync(this IProjectOwnershipAuthorizer? authorizer, Guid projectId, string permission, CancellationToken cancellationToken) =>
        authorizer is null ? Task.FromResult<Error?>(null) : authorizer.CheckPermissionAsync(projectId, permission, cancellationToken);

    /// <summary>
    /// Of <paramref name="projectIds"/>, the projects in which the signed-in user holds the project-scoped <paramref name="permission"/>.
    /// For a list that spans projects: what the person may not see is left out rather than failing the whole request. With no
    /// authorizer (or no resolver, or a background job) every project is kept, as before.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> FilterPermittedAsync(
        this IProjectOwnershipAuthorizer? authorizer, IEnumerable<Guid> projectIds, string permission, CancellationToken cancellationToken)
    {
        var all = projectIds.ToList();
        if (authorizer is null)
        {
            return all;
        }

        var permitted = new List<Guid>(all.Count);
        foreach (var projectId in all)
        {
            if (await authorizer.CheckPermissionAsync(projectId, permission, cancellationToken) is null)
            {
                permitted.Add(projectId);
            }
        }

        return permitted;
    }

    public static Task<Error?> ResponsibleAsync(this IProjectOwnershipAuthorizer? authorizer, Guid projectId, Guid? userId, CancellationToken cancellationToken) =>
        authorizer is null ? Task.FromResult<Error?>(null) : authorizer.CheckResponsibleAsync(projectId, userId, cancellationToken);
}
