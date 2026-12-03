using Microsoft.EntityFrameworkCore;
using Nexus.ProjectManagement.Progress.Application;
using Nexus.ProjectManagement.Progress.Application.Dtos;
using Nexus.ProjectManagement.Progress.Domain;
using Nexus.ProjectManagement.Progress.Infrastructure;
using Nexus.ProjectManagement.Progress.Permissions;
using NexusCore.Application.Approvals;
using NexusCore.Application.Identity.Permissions;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

/// <summary>
/// Delay reasons are decided per project: each operation asks for its own permission in the project it touches. (The progress reports
/// of the same module are not migrated yet and keep their organization-wide permissions.)
/// </summary>
public sealed class DelayReasonProjectPermissionTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 10, 12);

    private sealed class NotConfigured : IApprovalRequester
    {
        public Task<ApprovalRequestOutcome> RequestApprovalAsync(ApprovalSubject subject, CancellationToken ct) => Task.FromResult(ApprovalRequestOutcome.NotConfigured);
    }

    private sealed class Fixture
    {
        private readonly ProgrammableProjectRoles _roles = new();

        public ProgressDbContext Db { get; } = new(new DbContextOptionsBuilder<ProgressDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public Guid ProjectA { get; } = Guid.NewGuid();
        public Guid ProjectB { get; } = Guid.NewGuid();

        public Func<Guid, string, bool> Allow { get => _roles.Allow; set => _roles.Allow = value; }

        public DelayReasonService Reasons { get; }
        public DelayReasonService Seed { get; }

        public Fixture(bool withDecider = true)
        {
            Reasons = new DelayReasonService(new DelayReasonRepository(Db), Db, new NotConfigured(), permissions: _roles.Authorizer(withDecider));
            Seed = new DelayReasonService(new DelayReasonRepository(Db), Db, new NotConfigured());
        }

        public async Task<Guid> ReasonAsync(Guid project) => (await Seed.CreateAsync(NewReason(project), default)).Value!.Id;
    }

    private static CreateDelayReasonRequest NewReason(Guid project, string description = "Late supplier") =>
        new(Tenant, project, Day, DelayRootCause.Other, description, 5, null, null);

    /// <summary>Every operation, with the permission it needs. Delete is last: it removes the reason the others use.</summary>
    private static readonly (string Permission, string Name, Func<Fixture, Guid, Task<Error?>> Run)[] Operations =
    [
        (DelayReasonPermissions.View, "ListByProject", async (f, _) => ResultErrors.Of(await f.Reasons.ListByProjectAsync(f.ProjectA, default))),
        (DelayReasonPermissions.View, "Get", async (f, id) => ResultErrors.Of(await f.Reasons.GetAsync(id, default))),
        (DelayReasonPermissions.Create, "Create", async (f, _) => ResultErrors.Of(await f.Reasons.CreateAsync(NewReason(f.ProjectA, "New"), default))),
        (DelayReasonPermissions.Edit, "Update", async (f, id) => ResultErrors.Of(await f.Reasons.UpdateAsync(
            id, new UpdateDelayReasonRequest(Day, DelayRootCause.Funding, "Changed", 3, null, null), default))),
        (DelayReasonPermissions.Submit, "SubmitForApproval", async (f, id) => ResultErrors.Of(await f.Reasons.SubmitForApprovalAsync(id, default))),
        (DelayReasonPermissions.Delete, "Delete", async (f, id) => ResultErrors.Of(await f.Reasons.DeleteAsync(id, default))),
    ];

    [Fact]
    public void EveryDelayReasonPermission_IsDeclaredAsDecidedPerProject_AndTheTableCoversThemAll()
    {
        Assert.All(DelayReasonPermissions.All, permission => Assert.Equal(PermissionScope.Project, permission.Scope));
        Assert.All(ProgressPermissions.All, permission => Assert.Equal(PermissionScope.Global, permission.Scope));
        Assert.Equal(DelayReasonPermissions.All.Select(p => p.Name).Order(), Operations.Select(o => o.Permission).Distinct().Order());
    }

    [Fact]
    public async Task WhenTheUserHoldsNothingInTheProject_EveryOperationIsDenied_AndNothingChanges()
    {
        var f = new Fixture();
        var id = await f.ReasonAsync(f.ProjectA);

        foreach (var (_, name, run) in Operations)
        {
            Assert.True(ProgrammableProjectRoles.Denied == await run(f, id), $"{name} was not denied");
        }

        Assert.Equal(1, await f.Db.Set<DelayReason>().CountAsync());
        Assert.Equal("Late supplier", (await f.Seed.GetAsync(id, default)).Value!.Description);
    }

    [Fact]
    public async Task EachOperation_NeedsExactlyItsOwnPermission()
    {
        foreach (var held in DelayReasonPermissions.All.Select(p => p.Name))
        {
            var f = new Fixture { Allow = (_, asked) => asked == held };
            var id = await f.ReasonAsync(f.ProjectA);

            foreach (var (needs, name, run) in Operations)
            {
                var error = await run(f, id);
                Assert.True((error == ProgrammableProjectRoles.Denied) == (needs != held), $"{name} with only {held} held: {error?.Code ?? "allowed"}");
            }
        }
    }

    [Fact]
    public async Task ListsThatSpanProjects_KeepOnlyTheProjectsTheUserMayView()
    {
        var f = new Fixture();
        f.Allow = (project, permission) => permission == DelayReasonPermissions.View && project == f.ProjectA;
        var mine = await f.ReasonAsync(f.ProjectA);
        await f.ReasonAsync(f.ProjectB);

        var listed = (await f.Reasons.ListForProjectsAsync(new ListDelayReasonsForProjectsRequest([f.ProjectA, f.ProjectB]), default)).Value!;

        Assert.Equal([mine], listed.Select(reason => reason.Id));
    }

    [Fact]
    public async Task WithNoDeciderInstalled_NothingIsAsked_AndEveryOperationWorksAsBefore()
    {
        var f = new Fixture(withDecider: false);
        var id = await f.ReasonAsync(f.ProjectA);

        foreach (var (_, name, run) in Operations)
        {
            Assert.True(await run(f, id) != ProgrammableProjectRoles.Denied, $"{name} was denied with no decider installed");
        }
    }
}
