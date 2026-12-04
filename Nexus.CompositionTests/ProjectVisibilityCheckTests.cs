using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Domain;
using Nexus.ProjectManagement.Core.Permissions;
using NexusCore.SharedKernel.Interfaces;

namespace Nexus.CompositionTests;

/// <summary>Who may open a project at all: the portfolio's rule (owner, manager, granted by id or unit, the whole portfolio, manage-all), switch by switch.</summary>
public sealed class ProjectVisibilityCheckTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Manager = Guid.NewGuid();
    private static readonly Guid Unit = Guid.NewGuid();

    private sealed class SignedIn(Guid? user, params string[] permissions) : ICurrentUserContext
    {
        public Guid? UserId => user;
        public Guid? TenantId => Tenant;
        public string? Email => null;
        public string? IpAddress => null;
        public bool HasPermission(string permission) => permissions.Contains(permission);
    }

    private sealed class Grants(VisibilityGrant grant) : IVisibilityProvider
    {
        public Task<VisibilityGrant> GetGrantAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) => Task.FromResult(grant);
    }

    private sealed class Switches(VisibilityRules rules) : IVisibilityRules
    {
        public Task<VisibilityRules> GetAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(rules);
    }

    private static Project NewProject() =>
        new(Guid.NewGuid(), Tenant, "P", "P", ProjectType.Waterfall, Manager, Owner);

    private static VisibilityGrant GrantOf(Guid? project = null, Guid? unit = null) =>
        new(project is { } p ? new HashSet<Guid> { p } : [], new HashSet<Guid>(), unit is { } u ? new HashSet<Guid> { u } : []);

    private static Task<bool> SeesAsync(Project project, Guid? user, string[]? permissions = null, VisibilityGrant? grant = null, VisibilityRules? rules = null) =>
        new ProjectVisibilityCheck(
            new SignedIn(user, permissions ?? []),
            grant is null ? null : [new Grants(grant)],
            rules is null ? null : new Switches(rules)).CanSeeAsync(project, default);

    [Fact]
    public async Task OwnerAndManager_See_AnyoneElseDoesNot()
    {
        var project = NewProject();

        Assert.True(await SeesAsync(project, Owner));
        Assert.True(await SeesAsync(project, Manager));
        Assert.False(await SeesAsync(project, Guid.NewGuid()));
        Assert.False(await SeesAsync(project, Guid.NewGuid(), [ProjectPermissions.View]));
    }

    [Fact]
    public async Task WhoeverSeesThePortfolio_OrManagesAllProjects_SeesEvery()
    {
        var project = NewProject();

        Assert.True(await SeesAsync(project, Guid.NewGuid(), ["Portfolio.ViewAll"]));
        Assert.True(await SeesAsync(project, Guid.NewGuid(), [ProjectPermissions.ManageAll]));
    }

    [Fact]
    public async Task AGrantByProjectOrByUnit_Shows_AnotherProjectDoesNot()
    {
        var project = NewProject();

        Assert.True(await SeesAsync(project, Guid.NewGuid(), grant: GrantOf(project: project.Id)));
        Assert.False(await SeesAsync(project, Guid.NewGuid(), grant: GrantOf(project: Guid.NewGuid())));
        // A project in a unit the person is granted is seen; one outside it is not.
        Assert.False(await SeesAsync(project, Guid.NewGuid(), grant: GrantOf(unit: Unit)));
        var inUnit = NewProject();
        inUnit.UpdateDetails("P", "P", Manager, Owner, Unit, null, null, null, null, null, null, null, null, null, null);
        Assert.True(await SeesAsync(inUnit, Guid.NewGuid(), grant: GrantOf(unit: Unit)));
    }

    [Fact]
    public async Task TheOrganizationsSwitches_TurnOffSeeingByOwnerAndByManager()
    {
        var project = NewProject();
        var off = new VisibilityRules(ViewByOwner: false, ViewByManagerOrResponsible: false);

        Assert.False(await SeesAsync(project, Owner, rules: off));
        Assert.False(await SeesAsync(project, Manager, rules: off));
        // The whole-portfolio holder is not held back by them.
        Assert.True(await SeesAsync(project, Guid.NewGuid(), ["Portfolio.ViewAll"], rules: off));
    }

    [Fact]
    public async Task WithoutASignedInPerson_NothingIsHeldBack()
    {
        Assert.True(await SeesAsync(NewProject(), null));
    }
}
