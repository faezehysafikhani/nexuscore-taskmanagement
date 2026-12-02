using Microsoft.EntityFrameworkCore;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Application.Dtos;
using Nexus.ProjectManagement.Core.Domain;
using Nexus.ProjectManagement.RiskManagement.Application;
using Nexus.ProjectManagement.RiskManagement.Application.Dtos;
using Nexus.ProjectManagement.RiskManagement.Application.EventHandlers;
using Nexus.ProjectManagement.RiskManagement.Domain;
using Nexus.ProjectManagement.RiskManagement.Infrastructure;
using Nexus.ProjectManagement.RiskManagement.Permissions;
using NexusCore.Application.Approvals;
using NexusCore.Application.Identity.Permissions;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

/// <summary>
/// Risk permissions are decided per project: each operation asks for its own permission in the project it touches. Where no
/// project roles are installed nothing is asked and Risk behaves as it always did.
/// </summary>
public sealed class RiskProjectPermissionTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private sealed class SignedIn : ICurrentUserContext
    {
        public Guid? UserId => User;
        public Guid? TenantId => Tenant;
        public string? Email => null;
        public string? IpAddress => null;
    }

    private sealed class Resolver(Func<Guid, string, bool> allow) : IProjectPermissionResolver
    {
        public Task<bool> HasAsync(Guid projectId, string permission, CancellationToken ct) => Task.FromResult(allow(projectId, permission));

        public Task<IReadOnlySet<string>> ListAsync(Guid projectId, CancellationToken ct) =>
            Task.FromResult<IReadOnlySet<string>>(RiskPermissions.All.Select(p => p.Name).Where(name => allow(projectId, name)).ToHashSet());
    }

    private sealed class FakeProjects(params Project[] projects) : IProjectRepository
    {
        public Task<Project?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(projects.SingleOrDefault(p => p.Id == id));
        public Task<PagedResult<Project>> ListAsync(ListProjectsRequest request, CancellationToken ct) =>
            Task.FromResult(new PagedResult<Project>(projects, request.PageNumber, request.PageSize, projects.Length));
        public Task<bool> CodeExistsAsync(Guid tenantId, string code, Guid? excludeId, CancellationToken ct) => Task.FromResult(false);
        public Task AddAsync(Project project, CancellationToken ct) => Task.CompletedTask;
        public Task RemoveAsync(Project project, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class NotConfigured : IApprovalRequester
    {
        public Task<ApprovalRequestOutcome> RequestApprovalAsync(ApprovalSubject subject, CancellationToken ct) => Task.FromResult(ApprovalRequestOutcome.NotConfigured);
    }

    private sealed class Submitting : IApprovalRequester
    {
        public Task<ApprovalRequestOutcome> RequestApprovalAsync(ApprovalSubject subject, CancellationToken ct) => Task.FromResult(ApprovalRequestOutcome.Submitted);
    }

    private sealed class Fixture
    {
        public RiskManagementDbContext Db { get; } = new(new DbContextOptionsBuilder<RiskManagementDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public Project ProjectA { get; } = new(Guid.NewGuid(), Tenant, "A", "A", ProjectType.Waterfall);
        public Project ProjectB { get; } = new(Guid.NewGuid(), Tenant, "B", "B", ProjectType.Waterfall);

        /// <summary>What the project roles allow: (project, permission) -> held. Nothing, until a test says otherwise.</summary>
        public Func<Guid, string, bool> Allow { get; set; } = (_, _) => false;

        /// <summary>The services under test: they ask the project's roles (or nothing, without a resolver).</summary>
        public RiskService Risks { get; }
        public RiskResponseSubmissionService Responses { get; }
        public RiskResponseSubmissionRepository ResponseReports { get; }

        /// <summary>The same services with no rule at all, to put data in place and read it back.</summary>
        public RiskService Seed { get; }
        public RiskResponseSubmissionService SeedResponses { get; }

        public Fixture(bool withResolver = true, IApprovalRequester? responseApprovals = null)
        {
            var authorizer = new ProjectOwnershipAuthorizer(
                new FakeProjects(ProjectA, ProjectB), new SignedIn(), new ProjectOptions(),
                permissionResolver: withResolver ? new Resolver((project, permission) => Allow(project, permission)) : null);

            ResponseReports = new RiskResponseSubmissionRepository(Db);
            Seed = new RiskService(new RiskRepository(Db), Db, new NotConfigured(), new RiskSettingsRepository(Db));
            SeedResponses = new RiskResponseSubmissionService(ResponseReports, new RiskRepository(Db), Seed, Db, new NotConfigured());
            Risks = new RiskService(new RiskRepository(Db), Db, new NotConfigured(), new RiskSettingsRepository(Db), authorizer);
            Responses = new RiskResponseSubmissionService(
                ResponseReports, new RiskRepository(Db), Risks, Db, responseApprovals ?? new NotConfigured(), authorizer);
        }

        /// <summary>An approved risk in the project, put there without asking anyone.</summary>
        public async Task<Guid> ApprovedRiskAsync(Project project)
        {
            var risk = (await Seed.CreateAsync(new CreateRiskRequest(Tenant, project.Id, "Supplier delay", 3, 3, 3, "Dual sourcing", null), default)).Value!;
            await Seed.SubmitForApprovalAsync(risk.Id, default);
            return risk.Id;
        }

        public async Task<RiskResponseStatus> ResponseStatusOfAsync(Guid riskId) => (await Seed.GetAsync(riskId, default)).Value!.ResponseStatus;
    }

    private static Error? ErrorOf<T>(Result<T> result) => result.IsFailure ? result.Error : null;

    private static Error? ErrorOf(Result result) => result.IsFailure ? result.Error : null;

    /// <summary>Every operation of the Risk services that touches one project, with the permission it needs.</summary>
    private static readonly (string Permission, string Name, Func<Fixture, Guid, Task<Error?>> Run)[] Operations =
    [
        (RiskPermissions.View, "ListByProject", async (f, _) => ErrorOf(await f.Risks.ListByProjectAsync(f.ProjectA.Id, default))),
        (RiskPermissions.View, "GetMatrix", async (f, _) => ErrorOf(await f.Risks.GetMatrixAsync(f.ProjectA.Id, default))),
        (RiskPermissions.View, "Get", async (f, risk) => ErrorOf(await f.Risks.GetAsync(risk, default))),
        (RiskPermissions.View, "GetSettings", async (f, _) => ErrorOf(await f.Risks.GetSettingsAsync(f.ProjectA.Id, default))),
        (RiskPermissions.View, "ListResponseReports", async (f, risk) => ErrorOf(await f.Responses.ListByRiskAsync(risk, default))),
        (RiskPermissions.Create, "Create", async (f, _) => ErrorOf(await f.Risks.CreateAsync(
            new CreateRiskRequest(Tenant, f.ProjectA.Id, "New risk", 2, 2, 2, null, null), default))),
        (RiskPermissions.Edit, "Update", async (f, risk) => ErrorOf(await f.Risks.UpdateAsync(
            risk, new UpdateRiskRequest("Changed", 2, 2, 2, null, null), default))),
        (RiskPermissions.Edit, "ChangeResponseStatus", async (f, risk) => ErrorOf(await f.Risks.ChangeResponseStatusAsync(
            risk, new ChangeRiskResponseStatusRequest(RiskResponseStatus.InProgress), default))),
        (RiskPermissions.Edit, "SaveSettings", async (f, _) => ErrorOf(await f.Risks.SaveSettingsAsync(
            new SaveRiskSettingsRequest(Tenant, f.ProjectA.Id, null, null), default))),
        (RiskPermissions.Submit, "SubmitForApproval", async (f, risk) => ErrorOf(await f.Risks.SubmitForApprovalAsync(risk, default))),
        (RiskPermissions.SubmitResponse, "SubmitResponse", async (f, risk) => ErrorOf(await f.Responses.SubmitAsync(
            new SubmitRiskResponseRequest(Tenant, risk, RiskResponseStatus.InProgress, null), default))),
        (RiskPermissions.Delete, "Delete", async (f, risk) => ErrorOf(await f.Risks.DeleteAsync(risk, default)))
    ];

    // ---------------------------------------------------------------- the declaration

    [Fact]
    public void EveryRiskPermission_IsDeclaredAsDecidedPerProject()
    {
        Assert.Equal(6, RiskPermissions.All.Count);
        Assert.All(RiskPermissions.All, permission => Assert.Equal(PermissionScope.Project, permission.Scope));
    }

    [Fact]
    public void TheTableCoversEveryRiskPermission()
    {
        Assert.Equal(RiskPermissions.All.Select(p => p.Name).Order(), Operations.Select(o => o.Permission).Distinct().Order());
    }

    // ---------------------------------------------------------------- what is asked

    [Fact]
    public async Task WhenTheUserHoldsNothingInTheProject_EveryOperationIsDenied_AndNothingChanges()
    {
        var f = new Fixture();
        var risk = await f.ApprovedRiskAsync(f.ProjectA);
        var before = await f.Db.Set<Risk>().CountAsync();

        foreach (var (_, name, run) in Operations)
        {
            Assert.True(ProjectErrors.PermissionDenied == await run(f, risk), $"{name} was not denied");
        }

        var unchanged = (await f.Seed.GetAsync(risk, default)).Value!;
        Assert.Equal(before, await f.Db.Set<Risk>().CountAsync());
        Assert.Equal("Supplier delay", unchanged.Description);
        Assert.Equal(RiskResponseStatus.Planning, unchanged.ResponseStatus);
    }

    [Fact]
    public async Task EachOperation_NeedsExactlyItsOwnPermission()
    {
        foreach (var held in RiskPermissions.All.Select(p => p.Name))
        {
            var f = new Fixture { Allow = (_, asked) => asked == held };
            var risk = await f.ApprovedRiskAsync(f.ProjectA);

            // Delete is the last row of the table: it removes the risk the others use.
            foreach (var (needs, name, run) in Operations)
            {
                var error = await run(f, risk);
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
        var risk = await f.ApprovedRiskAsync(f.ProjectA);

        Assert.Equal(ProjectErrors.PermissionDenied, ErrorOf(await f.Risks.GetAsync(risk, default)));
        Assert.Equal(ProjectErrors.PermissionDenied, ErrorOf(await f.Risks.CreateAsync(
            new CreateRiskRequest(Tenant, f.ProjectA.Id, "New risk", 2, 2, 2, null, null), default)));
        Assert.True((await f.Risks.CreateAsync(new CreateRiskRequest(Tenant, f.ProjectB.Id, "New risk", 2, 2, 2, null, null), default)).IsSuccess);
    }

    // ---------------------------------------------------------------- lists that span projects

    [Fact]
    public async Task ListsThatSpanProjects_KeepOnlyTheProjectsTheUserMayView()
    {
        var f = new Fixture();
        f.Allow = (project, permission) => permission == RiskPermissions.View && project == f.ProjectA.Id;
        var riskA = await f.ApprovedRiskAsync(f.ProjectA);
        var riskB = await f.ApprovedRiskAsync(f.ProjectB);
        await f.SeedResponses.SubmitAsync(new SubmitRiskResponseRequest(Tenant, riskA, RiskResponseStatus.InProgress, null), default);
        await f.SeedResponses.SubmitAsync(new SubmitRiskResponseRequest(Tenant, riskB, RiskResponseStatus.InProgress, null), default);
        var both = new ListRisksForProjectsRequest([f.ProjectA.Id, f.ProjectB.Id]);

        var risks = (await f.Risks.ListForProjectsAsync(both, default)).Value!;
        var reports = (await f.Responses.ListForProjectsAsync(both, default)).Value!;
        var settings = (await f.Risks.GetSettingsForProjectsAsync(new RiskSettingsForProjectsRequest([f.ProjectA.Id, f.ProjectB.Id]), default)).Value!;

        Assert.Equal([riskA], risks.Select(risk => risk.Id));
        Assert.Equal([f.ProjectA.Id], reports.Select(report => report.ProjectId));
        Assert.Equal([f.ProjectA.Id], settings.Select(setting => setting.ProjectId));
    }

    [Fact]
    public async Task AListOfOnlyForbiddenProjects_IsEmpty_NotAnError()
    {
        var f = new Fixture();
        await f.ApprovedRiskAsync(f.ProjectA);

        var risks = await f.Risks.ListForProjectsAsync(new ListRisksForProjectsRequest([f.ProjectA.Id]), default);

        Assert.True(risks.IsSuccess);
        Assert.Empty(risks.Value!);
    }

    // ---------------------------------------------------------------- the response report and its verification

    [Fact]
    public async Task AReporterHoldingOnlyTheReportPermission_CanReport_AndTheRiskMoves()
    {
        var f = new Fixture { Allow = (_, permission) => permission == RiskPermissions.SubmitResponse };
        var risk = await f.ApprovedRiskAsync(f.ProjectA);

        var report = await f.Responses.SubmitAsync(new SubmitRiskResponseRequest(Tenant, risk, RiskResponseStatus.InProgress, "started"), default);

        Assert.True(report.IsSuccess);
        Assert.Equal(RiskResponseStatus.InProgress, await f.ResponseStatusOfAsync(risk));
        // Reporting is not editing: the same person still cannot change the status directly.
        Assert.Equal(ProjectErrors.PermissionDenied, ErrorOf(await f.Risks.ChangeResponseStatusAsync(
            risk, new ChangeRiskResponseStatusRequest(RiskResponseStatus.Completed), default)));
    }

    [Fact]
    public async Task AnApproverWithNoRoleInTheProject_StillMovesTheRisk_WhenTheyVerifyTheReport()
    {
        var f = new Fixture(responseApprovals: new Submitting());
        f.Allow = (_, permission) => permission == RiskPermissions.SubmitResponse;
        var risk = await f.ApprovedRiskAsync(f.ProjectA);
        var report = (await f.Responses.SubmitAsync(new SubmitRiskResponseRequest(Tenant, risk, RiskResponseStatus.Completed, null), default)).Value!;
        Assert.Equal(ApprovalStatus.PendingApproval, report.ApprovalStatus);
        Assert.Equal(RiskResponseStatus.Planning, await f.ResponseStatusOfAsync(risk));

        // The approver holds nothing in this project.
        f.Allow = (_, _) => false;
        await new RiskResponseApprovalGrantedHandler(f.ResponseReports, f.Risks, f.Db)
            .HandleAsync(new ApprovalGranted("RiskResponseStatus", report.Id, Tenant, null, null), default);

        Assert.Equal(RiskResponseStatus.Completed, await f.ResponseStatusOfAsync(risk));
        Assert.Equal(ApprovalStatus.Approved, (await f.ResponseReports.GetByIdAsync(report.Id, default))!.ApprovalStatus);
    }

    [Fact]
    public async Task TheVerifiedPath_DoesNotAskForTheEditPermission_ButTheOrdinaryOneDoes()
    {
        var f = new Fixture();
        var risk = await f.ApprovedRiskAsync(f.ProjectA);
        var inProgress = new ChangeRiskResponseStatusRequest(RiskResponseStatus.InProgress);

        Assert.Equal(ProjectErrors.PermissionDenied, ErrorOf(await f.Risks.ChangeResponseStatusAsync(risk, inProgress, default)));
        Assert.Null(ErrorOf(await f.Risks.ApplyVerifiedResponseStatusAsync(risk, inProgress, default)));
        Assert.Equal(RiskResponseStatus.InProgress, await f.ResponseStatusOfAsync(risk));
    }

    [Fact]
    public async Task TheVerifiedPath_StillOnlyMovesAnApprovedRisk()
    {
        var f = new Fixture();
        var draft = (await f.Seed.CreateAsync(new CreateRiskRequest(Tenant, f.ProjectA.Id, "Draft", 2, 2, 2, null, null), default)).Value!;

        var result = await f.Risks.ApplyVerifiedResponseStatusAsync(draft.Id, new ChangeRiskResponseStatusRequest(RiskResponseStatus.InProgress), default);

        Assert.Equal("conflict", result.Error.Code);
    }

    // ---------------------------------------------------------------- no project roles installed

    [Fact]
    public async Task WithNoResolverInstalled_NothingIsAsked_AndEveryOperationWorksAsBefore()
    {
        var f = new Fixture(withResolver: false);
        var risk = await f.ApprovedRiskAsync(f.ProjectA);

        foreach (var (_, name, run) in Operations)
        {
            Assert.True(await run(f, risk) != ProjectErrors.PermissionDenied, $"{name} was denied with no resolver installed");
        }

        var both = new ListRisksForProjectsRequest([f.ProjectA.Id, f.ProjectB.Id]);
        Assert.NotNull((await f.Risks.ListForProjectsAsync(both, default)).Value);
    }
}
