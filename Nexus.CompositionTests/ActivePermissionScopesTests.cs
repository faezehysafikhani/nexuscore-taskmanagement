using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NexusCore.Application;
using NexusCore.Application.Identity.Permissions;

namespace Nexus.CompositionTests;

/// <summary>
/// A scope a module declares for its permissions only counts in a host that installed what decides it. Until then those
/// permissions stay global there, and the policy still asks for the user's own grant, exactly as before.
/// </summary>
public sealed class ActivePermissionScopesTests
{
    private const string Declared = "Risks.Edit";

    private sealed class Catalog(params PermissionDefinition[] permissions) : IPermissionCatalog
    {
        public IReadOnlyList<PermissionDefinition> GetPermissions() => permissions;
    }

    private static readonly IPermissionCatalog Risks = new Catalog(
        new PermissionDefinition(Declared, "RiskManagement", "ویرایش ریسک‌ها", PermissionScope.Project),
        new PermissionDefinition("Projects.Create", "ProjectManagement", "ایجاد پروژه"));

    private static async Task<bool> PassesAsync(PermissionScopeMap? scopes, string permission, params string[] held)
    {
        var requirement = new PermissionRequirement(permission);
        var user = new ClaimsPrincipal(new ClaimsIdentity(held.Select(name => new Claim("permission", name)), "test"));
        var context = new AuthorizationHandlerContext([requirement], user, null);

        await new PermissionAuthorizationHandler(scopes).HandleAsync(context);

        return context.HasSucceeded;
    }

    // ---------------------------------------------------------------- the map

    [Fact]
    public void ADeclaredScopeThatIsNotActive_IsGlobal()
    {
        var map = new PermissionScopeMap([Risks], new ActivePermissionScopes());

        Assert.Equal(PermissionScope.Global, map.Of(Declared));
    }

    [Fact]
    public void ADeclaredScopeThatIsActive_Counts()
    {
        var active = new ActivePermissionScopes();
        active.Activate(PermissionScope.Project);

        var map = new PermissionScopeMap([Risks], active);

        Assert.Equal(PermissionScope.Project, map.Of(Declared));
        Assert.Equal(PermissionScope.Global, map.Of("Projects.Create"));
    }

    [Fact]
    public void WithoutAnActivation_EveryDeclaredScopeCounts()
    {
        Assert.Equal(PermissionScope.Project, new PermissionScopeMap([Risks]).Of(Declared));
    }

    // ---------------------------------------------------------------- the registration

    [Fact]
    public void ActivatingAScope_ReachesTheMap_WhateverTheOrderOfRegistration()
    {
        var before = new ServiceCollection();
        before.ActivatePermissionScope(PermissionScope.Project);
        before.AddApplication();

        var after = new ServiceCollection();
        after.AddApplication();
        after.ActivatePermissionScope(PermissionScope.Project);

        foreach (var services in new[] { before, after })
        {
            services.AddSingleton(Risks);
            using var provider = services.BuildServiceProvider();
            Assert.Equal(PermissionScope.Project, provider.GetRequiredService<PermissionScopeMap>().Of(Declared));
            Assert.Single(services, descriptor => descriptor.ServiceType == typeof(ActivePermissionScopes));
        }
    }

    [Fact]
    public void ActivatingTwice_KeepsOneRegistration()
    {
        var services = new ServiceCollection();

        services.ActivatePermissionScope(PermissionScope.Project);
        services.ActivatePermissionScope(PermissionScope.Project);

        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(ActivePermissionScopes));
    }

    [Fact]
    public void ARegisteredHostThatActivatesNothing_KeepsEveryPermissionGlobal()
    {
        var services = new ServiceCollection();
        services.AddApplication();
        services.AddSingleton(Risks);
        using var provider = services.BuildServiceProvider();

        Assert.Equal(PermissionScope.Global, provider.GetRequiredService<PermissionScopeMap>().Of(Declared));
    }

    // ---------------------------------------------------------------- the policy

    [Fact]
    public async Task AGlobalPermission_NeedsTheUsersOwnGrant()
    {
        var map = new PermissionScopeMap([Risks]);

        Assert.True(await PassesAsync(map, "Projects.Create", "Projects.Create"));
        Assert.False(await PassesAsync(map, "Projects.Create"));
        Assert.False(await PassesAsync(map, "Projects.Create", "Risks.Edit"));
    }

    [Fact]
    public async Task APermissionDecidedPerProject_IsLeftToTheService_SoAnyoneSignedInPassesThePolicy()
    {
        var active = new ActivePermissionScopes();
        active.Activate(PermissionScope.Project);
        var map = new PermissionScopeMap([Risks], active);

        Assert.True(await PassesAsync(map, Declared));
        Assert.True(await PassesAsync(map, Declared, Declared));
    }

    [Fact]
    public async Task ADeclaredButInactiveScope_StillNeedsTheUsersOwnGrant()
    {
        var map = new PermissionScopeMap([Risks], new ActivePermissionScopes());

        Assert.False(await PassesAsync(map, Declared));
        Assert.True(await PassesAsync(map, Declared, Declared));
    }

    [Fact]
    public async Task WithNoMapAtAll_ThePolicyIsExactlyWhatItWasBeforeScopesExisted()
    {
        Assert.False(await PassesAsync(null, Declared));
        Assert.True(await PassesAsync(null, Declared, Declared));
    }
}
