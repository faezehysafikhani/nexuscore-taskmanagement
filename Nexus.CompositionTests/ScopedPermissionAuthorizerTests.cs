using NexusCore.Application.Identity.Permissions;

namespace Nexus.CompositionTests;

/// <summary>
/// The one place modules ask whether the signed-in user may act in an item of a scope. With no decider for the scope it allows, so a
/// host that installs nothing for it is unchanged; with one, that decider is the rule.
/// </summary>
public sealed class ScopedPermissionAuthorizerTests
{
    private const string Permission = "Risks.Edit";

    private sealed class Decider(PermissionScope scope, bool answer) : IScopedPermissionDecider
    {
        public List<(Guid Item, string Permission)> Asked { get; } = [];

        public PermissionScope Scope => scope;

        public Task<bool> HasAsync(Guid scopeId, string permission, CancellationToken cancellationToken)
        {
            Asked.Add((scopeId, permission));
            return Task.FromResult(answer);
        }
    }

    [Fact]
    public async Task WithNoDeciderForTheScope_EveryoneIsAllowed()
    {
        var authorizer = new ScopedPermissionAuthorizer([]);

        Assert.True(await authorizer.HasAsync(PermissionScope.Project, Guid.NewGuid(), Permission, default));
        Assert.Null(await authorizer.RequireAsync(PermissionScope.Project, Guid.NewGuid(), Permission, default));
    }

    [Fact]
    public async Task TheDecidersAnswerIsTheRule_AndItIsAskedForTheItemAndPermissionGiven()
    {
        var project = Guid.NewGuid();
        var refusing = new Decider(PermissionScope.Project, false);

        var error = await new ScopedPermissionAuthorizer([refusing]).RequireAsync(PermissionScope.Project, project, Permission, default);

        Assert.Equal(ScopedPermissionErrors.Denied(PermissionScope.Project), error);
        Assert.Equal("forbidden", error!.Code);
        Assert.Equal([(project, Permission)], refusing.Asked);
        Assert.Null(await new ScopedPermissionAuthorizer([new Decider(PermissionScope.Project, true)]).RequireAsync(PermissionScope.Project, project, Permission, default));
    }

    [Fact]
    public async Task ADeciderForAnotherScope_IsNotAsked()
    {
        var projectDecider = new Decider(PermissionScope.Project, false);

        Assert.True(await new ScopedPermissionAuthorizer([projectDecider]).HasAsync(PermissionScope.Global, Guid.NewGuid(), Permission, default));
        Assert.Empty(projectDecider.Asked);
    }

    [Fact]
    public async Task AServiceHoldingNoAuthorizer_IsAllowedEverything()
    {
        IScopedPermissionAuthorizer? none = null;
        var items = new[] { Guid.NewGuid(), Guid.NewGuid() };

        Assert.Null(await none.RequireAsync(PermissionScope.Project, Guid.NewGuid(), Permission, default));
        Assert.Equal(items, await none.FilterAsync(PermissionScope.Project, items, Permission, default));
    }

    [Fact]
    public async Task FilteringKeepsOnlyTheItemsTheUserMayActIn_InTheirOrder()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        var onlyAandC = new ListDecider([a, c]);

        var kept = await new ScopedPermissionAuthorizer([onlyAandC]).FilterAsync(PermissionScope.Project, [a, b, c], Permission, default);

        Assert.Equal([a, c], kept);
    }

    private sealed class ListDecider(Guid[] allowed) : IScopedPermissionDecider
    {
        public PermissionScope Scope => PermissionScope.Project;

        public Task<bool> HasAsync(Guid scopeId, string permission, CancellationToken cancellationToken) => Task.FromResult(allowed.Contains(scopeId));
    }
}
