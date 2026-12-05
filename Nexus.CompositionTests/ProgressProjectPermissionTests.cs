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

/// <summary>Progress reports are decided per project: each operation asks for its own permission in the project it touches.</summary>
public sealed class ProgressProjectPermissionTests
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

        public ProgressService Reports { get; }
        public ProgressService Seed { get; }

        public Fixture(bool withDecider = true)
        {
            Reports = new ProgressService(new ProgressRepository(Db), Db, new NotConfigured(), permissions: _roles.Authorizer(withDecider));
            Seed = new ProgressService(new ProgressRepository(Db), Db, new NotConfigured());
        }

        public async Task<Guid> ReportAsync(Guid project) => (await Seed.CreateAsync(NewReport(project), default)).Value!.Id;
    }

    private static CreateProgressUpdateRequest NewReport(Guid project, string status = "On track") => new(Tenant, project, status, Day, 40, 35, null);

    /// <summary>Every operation, with the permission it needs. Delete is last: it removes the report the others use.</summary>
    private static readonly (string Permission, string Name, Func<Fixture, Guid, Task<Error?>> Run)[] Operations =
    [
        (ProgressPermissions.View, "ListByProject", async (f, _) => ResultErrors.Of(await f.Reports.ListByProjectAsync(f.ProjectA, default))),
        (ProgressPermissions.View, "Get", async (f, id) => ResultErrors.Of(await f.Reports.GetAsync(id, default))),
        (ProgressPermissions.Create, "Create", async (f, _) => ResultErrors.Of(await f.Reports.CreateAsync(NewReport(f.ProjectA, "New"), default))),
        (ProgressPermissions.Edit, "Update", async (f, id) => ResultErrors.Of(await f.Reports.UpdateAsync(id, new UpdateProgressUpdateRequest("Changed", 45, 40, null), default))),
        (ProgressPermissions.Submit, "SubmitForApproval", async (f, id) => ResultErrors.Of(await f.Reports.SubmitForApprovalAsync(id, default))),
        (ProgressPermissions.Delete, "Delete", async (f, id) => ResultErrors.Of(await f.Reports.DeleteAsync(id, default))),
    ];

    [Fact]
    public void EveryProgressPermission_IsDeclaredAsDecidedPerProject_AndTheTableCoversThemAll()
    {
        Assert.All(ProgressPermissions.All, permission => Assert.Equal(PermissionScope.Project, permission.Scope));
        Assert.Equal(ProgressPermissions.All.Select(p => p.Name).Order(), Operations.Select(o => o.Permission).Distinct().Order());
    }

    [Fact]
    public async Task WhenTheUserHoldsNothingInTheProject_EveryOperationIsDenied_AndNothingChanges()
    {
        var f = new Fixture();
        var id = await f.ReportAsync(f.ProjectA);

        foreach (var (_, name, run) in Operations)
        {
            Assert.True(ProgrammableProjectRoles.Denied == await run(f, id), $"{name} was not denied");
        }

        Assert.Equal(1, await f.Db.Set<ProgressUpdate>().CountAsync());
        Assert.Equal("On track", (await f.Seed.GetAsync(id, default)).Value!.StatusDescription);
    }

    [Fact]
    public async Task EachOperation_NeedsExactlyItsOwnPermission()
    {
        foreach (var held in ProgressPermissions.All.Select(p => p.Name))
        {
            var f = new Fixture { Allow = (_, asked) => asked == held };
            var id = await f.ReportAsync(f.ProjectA);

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
        f.Allow = (project, permission) => permission == ProgressPermissions.View && project == f.ProjectA;
        var mine = await f.ReportAsync(f.ProjectA);
        await f.ReportAsync(f.ProjectB);

        var listed = (await f.Reports.ListForProjectsAsync(new ListProgressUpdatesForProjectsRequest([f.ProjectA, f.ProjectB]), default)).Value!;

        Assert.Equal([mine], listed.Select(report => report.Id));
    }

    [Fact]
    public async Task WithNoDeciderInstalled_NothingIsAsked_AndEveryOperationWorksAsBefore()
    {
        var f = new Fixture(withDecider: false);
        var id = await f.ReportAsync(f.ProjectA);

        foreach (var (_, name, run) in Operations)
        {
            Assert.True(await run(f, id) != ProgrammableProjectRoles.Denied, $"{name} was denied with no decider installed");
        }
    }
}
