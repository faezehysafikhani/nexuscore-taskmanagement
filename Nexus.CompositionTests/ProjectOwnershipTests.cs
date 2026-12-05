using Microsoft.EntityFrameworkCore;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Application.Dtos;
using Nexus.ProjectManagement.Core.Domain;
using Nexus.ProjectManagement.Core.Permissions;
using Nexus.ProjectManagement.Progress.Application;
using Nexus.ProjectManagement.Progress.Application.Dtos;
using Nexus.ProjectManagement.Progress.Domain;
using Nexus.ProjectManagement.Progress.Infrastructure;
using Nexus.ProjectManagement.RiskManagement.Application;
using Nexus.ProjectManagement.RiskManagement.Application.Dtos;
using Nexus.ProjectManagement.RiskManagement.Infrastructure;
using Nexus.ProjectManagement.StakeholderManagement.Application;
using Nexus.ProjectManagement.StakeholderManagement.Application.Dtos;
using Nexus.ProjectManagement.StakeholderManagement.Domain;
using Nexus.ProjectManagement.StakeholderManagement.Infrastructure;
using NexusCore.Application.Approvals;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

/// <summary>What belongs to a project (risks, stakeholders, delay reasons ...) is changed only by its manager, owner, an administrator or its team - behind <c>ProjectOptions.EnforceOwnership</c>.</summary>
public sealed class ProjectOwnershipTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Manager = Guid.NewGuid();
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Member = Guid.NewGuid();
    private static readonly Guid Outsider = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 10, 12);

    private sealed class SignedIn(Guid? user, params string[] permissions) : ICurrentUserContext
    {
        public Guid? UserId => user;
        public Guid? TenantId => Tenant;
        public string? Email => null;
        public string? IpAddress => null;
        public bool HasPermission(string permission) => permissions.Contains(permission);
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

    private sealed class Team(Guid project, params Guid[] users) : IProjectMembershipReader
    {
        public Task<IReadOnlySet<Guid>> ListProjectIdsForUserAsync(Guid tenantId, Guid userId, CancellationToken ct) =>
            Task.FromResult<IReadOnlySet<Guid>>(users.Contains(userId) ? new HashSet<Guid> { project } : new HashSet<Guid>());
    }

    private sealed class NoApproval : IApprovalRequester
    {
        public Task<ApprovalRequestOutcome> RequestApprovalAsync(ApprovalSubject subject, CancellationToken ct) => Task.FromResult(ApprovalRequestOutcome.NotConfigured);
    }

    private static Project NewProject()
    {
        var project = new Project(Guid.NewGuid(), Tenant, "P", "P", ProjectType.Waterfall, Manager, Owner);
        project.UpdateDetails("P", "P", Manager, Owner, null, null, null, null, null, null, null, null, null, null, null);
        return project;
    }

    private static ProjectOwnershipAuthorizer Authorizer(Project project, Guid? user, bool enforce = true, params string[] permissions) =>
        new(new FakeProjects(project), new SignedIn(user, permissions), new ProjectOptions { EnforceOwnership = enforce }, new Team(project.Id, Member));

    [Fact]
    public async Task Manager_owner_and_admin_manage_the_team_contributes_and_an_outsider_does_neither()
    {
        var project = NewProject();
        foreach (var (user, permissions, manage, contribute) in new (Guid, string[], bool, bool)[]
        {
            (Manager, [], true, true),
            (Owner, [], true, true),
            (Admin, [ProjectPermissions.ManageAll], true, true),
            (Member, [], false, true),
            (Outsider, [], false, false),
        })
        {
            var authorizer = Authorizer(project, user, true, permissions);
            Assert.Equal(manage, await authorizer.CheckManageAsync(project.Id, default) is null);
            Assert.Equal(contribute, await authorizer.CheckContributeAsync(project.Id, default) is null);
        }

        Assert.Equal("project.forbidden", (await Authorizer(project, Outsider).CheckContributeAsync(project.Id, default))!.Code);
    }

    [Fact]
    public async Task With_the_rule_off_no_user_or_an_unknown_project_nothing_is_restricted()
    {
        var project = NewProject();
        Assert.Null(await Authorizer(project, Outsider, enforce: false).CheckManageAsync(project.Id, default));
        Assert.Null(await Authorizer(project, null).CheckManageAsync(project.Id, default));
        Assert.Null(await Authorizer(project, Outsider).CheckManageAsync(Guid.NewGuid(), default));
    }

    [Fact]
    public async Task Risks_are_closed_to_outsiders_open_to_the_team_and_untouched_with_the_rule_off()
    {
        var project = NewProject();
        var db = new RiskManagementDbContext(new DbContextOptionsBuilder<RiskManagementDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        RiskService As(Guid? user, bool enforce = true) => new(new RiskRepository(db), db, new NoApproval(), new RiskSettingsRepository(db), Authorizer(project, user, enforce));
        var request = new CreateRiskRequest(Tenant, project.Id, "Supplier delay", 3, 3, 3, null, null);

        Assert.Equal("project.forbidden", (await As(Outsider).CreateAsync(request, default)).Error.Code);
        var made = await As(Member).CreateAsync(request, default);
        Assert.True(made.IsSuccess);
        Assert.Equal("project.forbidden", (await As(Outsider).DeleteAsync(made.Value!.Id, default)).Error.Code);
        Assert.Equal("project.forbidden", (await As(Outsider).SubmitForApprovalAsync(made.Value.Id, default)).Error.Code);
        Assert.True((await As(Outsider, enforce: false).UpdateAsync(made.Value.Id, new UpdateRiskRequest("Changed", 3, 3, 3, null, null), default)).IsSuccess);
        Assert.Equal("project.forbidden", (await As(Member).SaveSettingsAsync(new SaveRiskSettingsRequest(Tenant, project.Id, null, null), default)).Error.Code); // settings need a manager
    }

    [Fact]
    public async Task A_risk_owner_must_belong_to_the_project_team()
    {
        var project = NewProject();
        var db = new RiskManagementDbContext(new DbContextOptionsBuilder<RiskManagementDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var service = new RiskService(new RiskRepository(db), db, new NoApproval(), new RiskSettingsRepository(db), Authorizer(project, Manager));

        Assert.Equal("validation.error", (await service.CreateAsync(new CreateRiskRequest(Tenant, project.Id, "R", 3, 3, 3, null, Outsider), default)).Error.Code);
        Assert.True((await service.CreateAsync(new CreateRiskRequest(Tenant, project.Id, "R", 3, 3, 3, null, Member), default)).IsSuccess);
        Assert.True((await service.CreateAsync(new CreateRiskRequest(Tenant, project.Id, "R", 3, 3, 3, null, Owner), default)).IsSuccess);
    }

    [Fact]
    public async Task A_team_member_changes_only_their_own_items_and_sees_only_their_own_drafts()
    {
        var project = NewProject();
        var db = new RiskManagementDbContext(new DbContextOptionsBuilder<RiskManagementDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        RiskService As(Guid? user, params string[] permissions) => new(new RiskRepository(db), db, new NoApproval(), new RiskSettingsRepository(db), Authorizer(project, user, true, permissions));
        async Task<Guid> MadeBy(Guid user, string text)
        {
            var made = await As(user).CreateAsync(new CreateRiskRequest(Tenant, project.Id, text, 3, 3, 3, null, null), default);
            Assert.True(made.IsSuccess);
            var risk = await db.Risks.SingleAsync(r => r.Id == made.Value!.Id);
            risk.CreatedByUserId = user; // what the audit interceptor stamps on a real database
            await db.SaveChangesAsync();
            return risk.Id;
        }

        var managers = await MadeBy(Manager, "manager's draft");
        var members = await MadeBy(Member, "member's draft");

        // Someone else's item is refused, one's own is not; the manager manages every item.
        Assert.Equal("project.forbidden", (await As(Member).DeleteAsync(managers, default)).Error.Code);
        Assert.Equal("project.forbidden", (await As(Member).SubmitForApprovalAsync(managers, default)).Error.Code);
        Assert.Equal("project.forbidden", (await As(Member).UpdateAsync(managers, new UpdateRiskRequest("x", 3, 3, 3, null, null), default)).Error.Code);

        // A draft is seen by its maker and the managers only.
        Assert.Equal([members], (await As(Member).ListByProjectAsync(project.Id, default)).Value!.Select(r => r.Id));
        Assert.Equal(2, (await As(Manager).ListByProjectAsync(project.Id, default)).Value!.Count);
        Assert.Equal(2, (await As(Admin, ProjectPermissions.ManageAll).ListForProjectsAsync(new ListRisksForProjectsRequest([project.Id]), default)).Value!.Count);

        Assert.True((await As(Member).SubmitForApprovalAsync(members, default)).IsSuccess);
        Assert.True((await As(Manager).SubmitForApprovalAsync(managers, default)).IsSuccess);
        Assert.Equal(2, (await As(Member).ListByProjectAsync(project.Id, default)).Value!.Count); // sent items are everyone's
        Assert.True((await As(Member).DeleteAsync(members, default)).IsSuccess);
        Assert.True((await As(Manager).DeleteAsync(managers, default)).IsSuccess);
    }

    [Fact]
    public async Task Stakeholders_and_delay_reasons_follow_the_same_rule()
    {
        var project = NewProject();
        var stakeholderDb = new StakeholderManagementDbContext(new DbContextOptionsBuilder<StakeholderManagementDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        StakeholderService Stakeholders(Guid? user) => new(new StakeholderRepository(stakeholderDb), stakeholderDb, new NoApproval(), new StakeholderSettingsRepository(stakeholderDb), Authorizer(project, user));
        var delayDb = new ProgressDbContext(new DbContextOptionsBuilder<ProgressDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        DelayReasonService Delays(Guid? user) => new(new DelayReasonRepository(delayDb), delayDb, new NoApproval(), Authorizer(project, user));

        var stakeholder = new CreateStakeholderRequest(Tenant, project.Id, "Ministry", false, null, null, PowerLevel.High, InterestLevel.High, null, null);
        Assert.Equal("project.forbidden", (await Stakeholders(Outsider).CreateAsync(stakeholder, default)).Error.Code);
        var madeStakeholder = await Stakeholders(Manager).CreateAsync(stakeholder, default);
        Assert.True(madeStakeholder.IsSuccess);
        Assert.Equal("project.forbidden", (await Stakeholders(Outsider).DeleteAsync(madeStakeholder.Value!.Id, default)).Error.Code);
        Assert.Equal("project.forbidden", (await Stakeholders(Member).DeleteAsync(madeStakeholder.Value.Id, default)).Error.Code); // not the member's own
        Assert.True((await Stakeholders(Manager).DeleteAsync(madeStakeholder.Value.Id, default)).IsSuccess);

        var delay = new CreateDelayReasonRequest(Tenant, project.Id, Day, DelayRootCause.Other, "late", null, null, null);
        Assert.Equal("project.forbidden", (await Delays(Outsider).CreateAsync(delay, default)).Error.Code);
        var madeDelay = await Delays(Owner).CreateAsync(delay, default);
        Assert.True(madeDelay.IsSuccess);
        Assert.Equal("project.forbidden", (await Delays(Outsider).SubmitForApprovalAsync(madeDelay.Value!.Id, default)).Error.Code);
    }
}
