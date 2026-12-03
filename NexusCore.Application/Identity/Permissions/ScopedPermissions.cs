using NexusCore.SharedKernel.Results;

namespace NexusCore.Application.Identity.Permissions;

/// <summary>What a decider may need to know about the single item a permission is asked for (an activity, a task) within its scope.</summary>
/// <param name="ResponsibleUserId">The person responsible for the item, if it has one.</param>
public sealed record ScopedItem(Guid? ResponsibleUserId);

/// <summary>
/// Decides permissions of one <see cref="PermissionScope"/> for the signed-in user, in one item of that scope (a project, for
/// <see cref="PermissionScope.Project"/>). Registered by whatever a host installs to decide that scope - for projects, the project-roles
/// integration. With none registered for a scope, <see cref="IScopedPermissionAuthorizer"/> allows, so the scope's permissions stay
/// what the endpoint policies make them, exactly as before scopes existed.
/// </summary>
public interface IScopedPermissionDecider
{
    PermissionScope Scope { get; }

    /// <summary>
    /// Whether the signed-in user holds <paramref name="permission"/> in the item <paramref name="scopeId"/>. An item that does not exist,
    /// or that the user cannot see, is one they hold nothing in: the answer must be no, because the endpoint policy of a per-scope
    /// permission does not look at the user's own grants (see <see cref="PermissionAuthorizationHandler"/>). With no signed-in user
    /// (a background job) the answer is yes.
    /// </summary>
    Task<bool> HasAsync(Guid scopeId, string permission, CancellationToken cancellationToken);

    /// <summary>
    /// The same question for one item inside the scope. A decider that knows nothing item-specific answers as for the scope
    /// (the default), so deciders written before items existed are unchanged.
    /// </summary>
    Task<bool> HasAsync(Guid scopeId, string permission, ScopedItem item, CancellationToken cancellationToken) =>
        HasAsync(scopeId, permission, cancellationToken);
}

/// <summary>
/// The single place a module asks "may the signed-in user do this here?" for a permission decided per item of a scope. Every module
/// can use it, whether or not it references the module that owns the scope's items: it depends on NexusCore only.
/// </summary>
public interface IScopedPermissionAuthorizer
{
    /// <summary>True when allowed. With no decider registered for <paramref name="scope"/>, always true.</summary>
    Task<bool> HasAsync(PermissionScope scope, Guid scopeId, string permission, CancellationToken cancellationToken);

    /// <summary>The same for one item inside the scope (see <see cref="ScopedItem"/>).</summary>
    Task<bool> HasAsync(PermissionScope scope, Guid scopeId, string permission, ScopedItem item, CancellationToken cancellationToken);
}

/// <summary>Asks the decider registered for the scope; with none, allows.</summary>
public sealed class ScopedPermissionAuthorizer(IEnumerable<IScopedPermissionDecider> deciders) : IScopedPermissionAuthorizer
{
    private readonly IReadOnlyList<IScopedPermissionDecider> _deciders = deciders.ToList();

    public Task<bool> HasAsync(PermissionScope scope, Guid scopeId, string permission, CancellationToken cancellationToken) =>
        _deciders.FirstOrDefault(decider => decider.Scope == scope) is { } decider
            ? decider.HasAsync(scopeId, permission, cancellationToken)
            : Task.FromResult(true);

    public Task<bool> HasAsync(PermissionScope scope, Guid scopeId, string permission, ScopedItem item, CancellationToken cancellationToken) =>
        _deciders.FirstOrDefault(decider => decider.Scope == scope) is { } decider
            ? decider.HasAsync(scopeId, permission, item, cancellationToken)
            : Task.FromResult(true);
}

public static class ScopedPermissionErrors
{
    /// <summary>The refusal for a permission the user does not hold in that item (HTTP 403).</summary>
    public static Error Denied(PermissionScope scope) => scope switch
    {
        PermissionScope.Project => Error.Forbidden("در این پروژه دسترسی لازم برای این کار را ندارید."),
        _ => Error.Forbidden("دسترسی لازم برای این کار را ندارید.")
    };
}

/// <summary>Lets a service hold the authorizer as optional: none means no rule, exactly as before.</summary>
public static class ScopedPermissionAuthorizerExtensions
{
    /// <summary>Null when allowed; <see cref="ScopedPermissionErrors.Denied"/> when not.</summary>
    public static async Task<Error?> RequireAsync(
        this IScopedPermissionAuthorizer? authorizer, PermissionScope scope, Guid scopeId, string permission, CancellationToken cancellationToken) =>
        authorizer is null || await authorizer.HasAsync(scope, scopeId, permission, cancellationToken)
            ? null
            : ScopedPermissionErrors.Denied(scope);

    /// <summary>Like <see cref="RequireAsync(IScopedPermissionAuthorizer?, PermissionScope, Guid, string, CancellationToken)"/>, for one item (see <see cref="ScopedItem"/>).</summary>
    public static async Task<Error?> RequireAsync(
        this IScopedPermissionAuthorizer? authorizer, PermissionScope scope, Guid scopeId, string permission, ScopedItem item, CancellationToken cancellationToken) =>
        authorizer is null || await authorizer.HasAsync(scope, scopeId, permission, item, cancellationToken)
            ? null
            : ScopedPermissionErrors.Denied(scope);

    /// <summary>
    /// Of <paramref name="scopeIds"/>, those in which the user holds <paramref name="permission"/>. For a list that spans items: what the
    /// person may not see is left out rather than failing the whole request.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> FilterAsync(
        this IScopedPermissionAuthorizer? authorizer, PermissionScope scope, IEnumerable<Guid> scopeIds, string permission, CancellationToken cancellationToken)
    {
        var all = scopeIds.ToList();
        if (authorizer is null)
        {
            return all;
        }

        var permitted = new List<Guid>(all.Count);
        foreach (var scopeId in all)
        {
            if (await authorizer.HasAsync(scope, scopeId, permission, cancellationToken))
            {
                permitted.Add(scopeId);
            }
        }

        return permitted;
    }
}
