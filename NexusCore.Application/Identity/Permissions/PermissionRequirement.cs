using Microsoft.AspNetCore.Authorization;

namespace NexusCore.Application.Identity.Permissions;

/// <summary>
/// Lives in Application (not the Api host) so every module's own AddXxxApplication() can
/// register AddAuthorization policies for its own permissions without depending on
/// NexusCore.Api - the composition host is meant to depend on modules, never the other way.
/// </summary>
public sealed class PermissionRequirement(string permission) : IAuthorizationRequirement
{
    public string Permission { get; } = permission;
}

/// <summary>
/// A user holding the permission passes. A permission that this host decides per project (see <see cref="PermissionScope.Project"/>
/// and <see cref="ActivePermissionScopes"/>) is not judged here, because an endpoint policy cannot know the project: every signed-in
/// user passes the policy and the module's service decides, in the project concerned. A module declares such a scope only together
/// with those service checks - without them its endpoints would be open to any signed-in user.
/// </summary>
public sealed class PermissionAuthorizationHandler(PermissionScopeMap? scopes = null) : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (context.User.HasClaim("permission", requirement.Permission)
            || scopes?.Of(requirement.Permission) == PermissionScope.Project)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
