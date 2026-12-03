using NexusCore.Application.Identity.Permissions;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

/// <summary>
/// The project roles a module's service tests run against: a programmable answer to "does the signed-in user hold this permission in
/// this project", behind the real <see cref="ScopedPermissionAuthorizer"/>. Shared by every module migrated to per-project permissions.
/// </summary>
internal sealed class ProgrammableProjectRoles
{
    /// <summary>The refusal every module answers with when the project's roles do not allow an operation.</summary>
    public static Error Denied { get; } = ScopedPermissionErrors.Denied(PermissionScope.Project);

    /// <summary>(project, permission) -> held. Nothing, until a test says otherwise.</summary>
    public Func<Guid, string, bool> Allow { get; set; } = (_, _) => false;

    /// <summary>The real authorizer asking <see cref="Allow"/> - or, without a decider, a host with no project roles installed.</summary>
    public IScopedPermissionAuthorizer Authorizer(bool withDecider = true) =>
        new ScopedPermissionAuthorizer(withDecider ? [new Decider(this)] : []);

    private sealed class Decider(ProgrammableProjectRoles roles) : IScopedPermissionDecider
    {
        public PermissionScope Scope => PermissionScope.Project;

        public Task<bool> HasAsync(Guid scopeId, string permission, CancellationToken cancellationToken) => Task.FromResult(roles.Allow(scopeId, permission));
    }
}

internal static class ResultErrors
{
    public static Error? Of<T>(Result<T> result) => result.IsFailure ? result.Error : null;

    public static Error? Of(Result result) => result.IsFailure ? result.Error : null;
}
