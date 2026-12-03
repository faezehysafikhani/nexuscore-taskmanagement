using Microsoft.EntityFrameworkCore;
using Nexus.ProjectManagement.Team.Application;
using Nexus.ProjectManagement.Team.Application.Dtos;
using Nexus.ProjectManagement.Team.Domain;
using Nexus.ProjectManagement.Team.Infrastructure;
using Nexus.ProjectManagement.Team.Permissions;
using NexusCore.Application.Identity.Permissions;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

/// <summary>
/// The project team is decided per project: each operation asks for its own permission in the team's project. Picking people to add
/// needs the permission to change the team, not only to see it.
/// </summary>
public sealed class TeamProjectPermissionTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private sealed class Fixture
    {
        private readonly ProgrammableProjectRoles _roles = new();

        public TeamDbContext Db { get; } = new(new DbContextOptionsBuilder<TeamDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public Guid ProjectA { get; } = Guid.NewGuid();
        public Guid ProjectB { get; } = Guid.NewGuid();

        public Func<Guid, string, bool> Allow { get => _roles.Allow; set => _roles.Allow = value; }

        // The identity service is only reached by an allowed "available users"; these tests stop before it.
        public TeamService Team { get; }
        public TeamService Seed { get; }

        public Fixture(bool withDecider = true)
        {
            Team = new TeamService(new TeamRepository(Db), Db, identityService: null!, permissions: _roles.Authorizer(withDecider));
            Seed = new TeamService(new TeamRepository(Db), Db, identityService: null!);
        }

        public async Task<(Guid Member, Guid Governance)> SeedAsync(Guid project) =>
            ((await Seed.AddMemberAsync(new AddProjectMemberRequest(Tenant, project, Guid.NewGuid(), "Engineer"), default)).Value!.Id,
             (await Seed.CreateGovernanceRoleAsync(new CreateGovernanceRoleRequest(Tenant, project, "Sponsor", null, null, null, null, null), default)).Value!.Id);
    }

    /// <summary>Every operation except "available users" (below), with the permission it needs. The removals are last.</summary>
    private static readonly (string Permission, string Name, Func<Fixture, (Guid Member, Guid Governance), Task<Error?>> Run)[] Operations =
    [
        (TeamPermissions.View, "ListMembers", async (f, _) => ResultErrors.Of(await f.Team.ListMembersAsync(f.ProjectA, default))),
        (TeamPermissions.View, "ListGovernanceRoles", async (f, _) => ResultErrors.Of(await f.Team.ListGovernanceRolesAsync(f.ProjectA, default))),
        (TeamPermissions.ManageMembers, "AddMember", async (f, _) => ResultErrors.Of(await f.Team.AddMemberAsync(
            new AddProjectMemberRequest(Tenant, f.ProjectA, Guid.NewGuid(), null), default))),
        (TeamPermissions.ManageMembers, "UpdateMember", async (f, ids) => ResultErrors.Of(await f.Team.UpdateMemberAsync(ids.Member, new UpdateProjectMemberRequest("Lead"), default))),
        (TeamPermissions.ManageMembers, "SetTeam", async (f, _) => ResultErrors.Of(await f.Team.SetTeamAsync(
            new SetProjectTeamRequest(Tenant, f.ProjectB, [Guid.NewGuid()]), default))),
        (TeamPermissions.ManageGovernance, "CreateGovernanceRole", async (f, _) => ResultErrors.Of(await f.Team.CreateGovernanceRoleAsync(
            new CreateGovernanceRoleRequest(Tenant, f.ProjectA, "Steering", null, null, null, null, null), default))),
        (TeamPermissions.ManageGovernance, "UpdateGovernanceRole", async (f, ids) => ResultErrors.Of(await f.Team.UpdateGovernanceRoleAsync(
            ids.Governance, new UpdateGovernanceRoleRequest("Sponsor (changed)", null, null, null, null, null), default))),
        (TeamPermissions.ManageGovernance, "DeleteGovernanceRole", async (f, ids) => ResultErrors.Of(await f.Team.DeleteGovernanceRoleAsync(ids.Governance, default))),
        (TeamPermissions.ManageMembers, "RemoveMember", async (f, ids) => ResultErrors.Of(await f.Team.RemoveMemberAsync(ids.Member, default))),
    ];

    [Fact]
    public void EveryTeamPermission_IsDeclaredAsDecidedPerProject_AndTheTableCoversThemAll()
    {
        Assert.All(TeamPermissions.All, permission => Assert.Equal(PermissionScope.Project, permission.Scope));
        Assert.Equal(TeamPermissions.All.Select(p => p.Name).Order(), Operations.Select(o => o.Permission).Distinct().Order());
    }

    [Fact]
    public async Task WhenTheUserHoldsNothingInTheProject_EveryOperationIsDenied_AndTheTeamStaysAsItWas()
    {
        var f = new Fixture();
        var ids = await f.SeedAsync(f.ProjectA);

        foreach (var (_, name, run) in Operations)
        {
            Assert.True(ProgrammableProjectRoles.Denied == await run(f, ids), $"{name} was not denied");
        }

        Assert.Equal(1, await f.Db.Set<ProjectMember>().CountAsync());
        Assert.Equal(1, await f.Db.Set<GovernanceRole>().CountAsync());
        Assert.Equal("Engineer", (await f.Db.Set<ProjectMember>().SingleAsync()).RoleTitle);
    }

    [Fact]
    public async Task EachOperation_NeedsExactlyItsOwnPermission()
    {
        foreach (var held in TeamPermissions.All.Select(p => p.Name))
        {
            var f = new Fixture { Allow = (_, asked) => asked == held };
            var ids = await f.SeedAsync(f.ProjectA);

            foreach (var (needs, name, run) in Operations)
            {
                var error = await run(f, ids);
                Assert.True((error == ProgrammableProjectRoles.Denied) == (needs != held), $"{name} with only {held} held: {error?.Code ?? "allowed"}");
            }
        }
    }

    [Fact]
    public async Task ThePeopleToPickFrom_NeedTheManageMembersPermission_SeeingTheTeamIsNotEnough()
    {
        var f = new Fixture { Allow = (_, permission) => permission == TeamPermissions.View };

        Assert.Equal(ProgrammableProjectRoles.Denied, ResultErrors.Of(await f.Team.ListAvailableUsersAsync(Tenant, f.ProjectA, default)));
    }

    [Fact]
    public async Task ListsThatSpanProjects_KeepOnlyTheProjectsTheUserMayView()
    {
        var f = new Fixture();
        f.Allow = (project, permission) => permission == TeamPermissions.View && project == f.ProjectA;
        var mine = (await f.SeedAsync(f.ProjectA)).Member;
        await f.SeedAsync(f.ProjectB);

        var listed = (await f.Team.ListMembersForProjectsAsync(new ListMembersForProjectsRequest([f.ProjectA, f.ProjectB]), default)).Value!;

        Assert.Equal([mine], listed.Select(member => member.Id));
    }

    [Fact]
    public async Task WithNoDeciderInstalled_NothingIsAsked_AndEveryOperationWorksAsBefore()
    {
        var f = new Fixture(withDecider: false);
        var ids = await f.SeedAsync(f.ProjectA);

        foreach (var (_, name, run) in Operations)
        {
            Assert.True(await run(f, ids) != ProgrammableProjectRoles.Denied, $"{name} was denied with no decider installed");
        }
    }
}
