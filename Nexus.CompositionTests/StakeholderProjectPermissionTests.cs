using Microsoft.EntityFrameworkCore;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Domain;
using Nexus.ProjectManagement.StakeholderManagement.Application;
using Nexus.ProjectManagement.StakeholderManagement.Application.Dtos;
using Nexus.ProjectManagement.StakeholderManagement.Domain;
using Nexus.ProjectManagement.StakeholderManagement.Infrastructure;
using Nexus.ProjectManagement.StakeholderManagement.Permissions;
using NexusCore.Application.Approvals;
using NexusCore.Application.Identity.Permissions;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

/// <summary>
/// Stakeholder permissions are decided per project: each operation asks for its own permission in the project it touches. Where no
/// project roles are installed nothing is asked and Stakeholder behaves as it always did.
/// </summary>
public sealed class StakeholderProjectPermissionTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private sealed class NotConfigured : IApprovalRequester
    {
        public Task<ApprovalRequestOutcome> RequestApprovalAsync(ApprovalSubject subject, CancellationToken ct) => Task.FromResult(ApprovalRequestOutcome.NotConfigured);
    }

    private sealed class Fixture
    {
        private readonly ProgrammableProjectRoles _roles;

        public StakeholderManagementDbContext Db { get; } = new(new DbContextOptionsBuilder<StakeholderManagementDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public Project ProjectA { get; } = new(Guid.NewGuid(), Tenant, "A", "A", ProjectType.Waterfall);
        public Project ProjectB { get; } = new(Guid.NewGuid(), Tenant, "B", "B", ProjectType.Waterfall);

        /// <summary>What the project roles allow: (project, permission) -> held. Nothing, until a test says otherwise.</summary>
        public Func<Guid, string, bool> Allow { get => _roles.Allow; set => _roles.Allow = value; }

        /// <summary>The service under test: it asks the project's roles (or nothing, without a resolver).</summary>
        public StakeholderService Stakeholders { get; }

        /// <summary>The same service with no rule at all, to put data in place and read it back.</summary>
        public StakeholderService Seed { get; }

        public Fixture(bool withResolver = true)
        {
            _roles = new ProgrammableProjectRoles(Tenant, ProjectA, ProjectB);
            Seed = new StakeholderService(new StakeholderRepository(Db), Db, new NotConfigured(), new StakeholderSettingsRepository(Db));
            Stakeholders = new StakeholderService(new StakeholderRepository(Db), Db, new NotConfigured(), new StakeholderSettingsRepository(Db), _roles.Authorizer(withResolver));
        }

        public async Task<Guid> StakeholderAsync(Project project, string name = "Supplier")
        {
            var created = await Seed.CreateAsync(NewStakeholder(project.Id, name), default);
            return created.Value!.Id;
        }
    }

    private static CreateStakeholderRequest NewStakeholder(Guid project, string name = "Supplier") =>
        new(Tenant, project, name, false, null, null, PowerLevel.High, InterestLevel.High, null, null);

    /// <summary>Every operation of the Stakeholder service that touches one project, with the permission it needs. Delete is last: it removes the stakeholder the others use.</summary>
    private static readonly (string Permission, string Name, Func<Fixture, Guid, Task<Error?>> Run)[] Operations =
    [
        (StakeholderPermissions.View, "ListByProject", async (f, _) => ResultErrors.Of(await f.Stakeholders.ListByProjectAsync(f.ProjectA.Id, default))),
        (StakeholderPermissions.View, "GetMatrix", async (f, _) => ResultErrors.Of(await f.Stakeholders.GetMatrixAsync(f.ProjectA.Id, default))),
        (StakeholderPermissions.View, "Get", async (f, id) => ResultErrors.Of(await f.Stakeholders.GetAsync(id, default))),
        (StakeholderPermissions.View, "GetSettings", async (f, _) => ResultErrors.Of(await f.Stakeholders.GetSettingsAsync(f.ProjectA.Id, default))),
        (StakeholderPermissions.Create, "Create", async (f, _) => ResultErrors.Of(await f.Stakeholders.CreateAsync(NewStakeholder(f.ProjectA.Id, "New"), default))),
        (StakeholderPermissions.Edit, "Update", async (f, id) => ResultErrors.Of(await f.Stakeholders.UpdateAsync(
            id, new UpdateStakeholderRequest("Changed", false, null, null, PowerLevel.Low, InterestLevel.Low, null, null), default))),
        (StakeholderPermissions.Edit, "SaveSettings", async (f, _) => ResultErrors.Of(await f.Stakeholders.SaveSettingsAsync(
            new SaveStakeholderSettingsRequest(Tenant, f.ProjectA.Id, "Meet weekly", null, null, null), default))),
        (StakeholderPermissions.Submit, "SubmitForApproval", async (f, id) => ResultErrors.Of(await f.Stakeholders.SubmitForApprovalAsync(id, default))),
        (StakeholderPermissions.Delete, "Delete", async (f, id) => ResultErrors.Of(await f.Stakeholders.DeleteAsync(id, default)))
    ];

    [Fact]
    public void EveryStakeholderPermission_IsDeclaredAsDecidedPerProject_AndTheTableCoversThemAll()
    {
        Assert.All(StakeholderPermissions.All, permission => Assert.Equal(PermissionScope.Project, permission.Scope));
        Assert.Equal(StakeholderPermissions.All.Select(p => p.Name).Order(), Operations.Select(o => o.Permission).Distinct().Order());
    }

    [Fact]
    public async Task WhenTheUserHoldsNothingInTheProject_EveryOperationIsDenied_AndNothingChanges()
    {
        var f = new Fixture();
        var id = await f.StakeholderAsync(f.ProjectA);

        foreach (var (_, name, run) in Operations)
        {
            Assert.True(ProjectErrors.PermissionDenied == await run(f, id), $"{name} was not denied");
        }

        Assert.Equal(1, await f.Db.Set<Stakeholder>().CountAsync());
        Assert.Equal("Supplier", (await f.Seed.GetAsync(id, default)).Value!.Name);
        Assert.True((await f.Seed.GetSettingsAsync(f.ProjectA.Id, default)).Value!.IsDefault);
    }

    [Fact]
    public async Task EachOperation_NeedsExactlyItsOwnPermission()
    {
        foreach (var held in StakeholderPermissions.All.Select(p => p.Name))
        {
            var f = new Fixture { Allow = (_, asked) => asked == held };
            var id = await f.StakeholderAsync(f.ProjectA);

            foreach (var (needs, name, run) in Operations)
            {
                var error = await run(f, id);
                if (needs == held)
                {
                    Assert.True(error != ProjectErrors.PermissionDenied, $"{name} was denied although {held} is held");
                }
                else
                {
                    Assert.True(error == ProjectErrors.PermissionDenied, $"{name} was not denied with only {held} held");
                }
            }
        }
    }

    [Fact]
    public async Task APermissionHeldInAnotherProject_DoesNotCount()
    {
        var f = new Fixture();
        f.Allow = (project, _) => project == f.ProjectB.Id;
        var id = await f.StakeholderAsync(f.ProjectA);

        Assert.Equal(ProjectErrors.PermissionDenied, ResultErrors.Of(await f.Stakeholders.GetAsync(id, default)));
        Assert.True((await f.Stakeholders.CreateAsync(NewStakeholder(f.ProjectB.Id, "Elsewhere"), default)).IsSuccess);
    }

    [Fact]
    public async Task ListsThatSpanProjects_KeepOnlyTheProjectsTheUserMayView()
    {
        var f = new Fixture();
        f.Allow = (project, permission) => permission == StakeholderPermissions.View && project == f.ProjectA.Id;
        var mine = await f.StakeholderAsync(f.ProjectA);
        await f.StakeholderAsync(f.ProjectB);
        var both = new[] { f.ProjectA.Id, f.ProjectB.Id };

        var stakeholders = (await f.Stakeholders.ListForProjectsAsync(new ListStakeholdersForProjectsRequest(both), default)).Value!;
        var settings = (await f.Stakeholders.GetSettingsForProjectsAsync(new StakeholderSettingsForProjectsRequest(both), default)).Value!;

        Assert.Equal([mine], stakeholders.Select(s => s.Id));
        Assert.Equal([f.ProjectA.Id], settings.Select(s => s.ProjectId));
    }

    [Fact]
    public async Task WithNoResolverInstalled_NothingIsAsked_AndEveryOperationWorksAsBefore()
    {
        var f = new Fixture(withResolver: false);
        var id = await f.StakeholderAsync(f.ProjectA);

        foreach (var (_, name, run) in Operations)
        {
            Assert.True(await run(f, id) != ProjectErrors.PermissionDenied, $"{name} was denied with no resolver installed");
        }
    }
}
