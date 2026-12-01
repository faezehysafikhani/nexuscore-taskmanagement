using Microsoft.EntityFrameworkCore;
using Nexus.Integrations.ProjectGovernance.Application;
using Nexus.ProjectManagement.Contracts.Application;
using Nexus.ProjectManagement.Contracts.Application.Dtos;
using Nexus.ProjectManagement.Contracts.Domain;
using Nexus.ProjectManagement.Contracts.Infrastructure;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Application.Dtos;
using Nexus.ProjectManagement.Core.Domain;
using Nexus.ProjectManagement.Core.Permissions;
using NexusCore.Application.Approvals;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

/// <summary>The per-project contract / invoice access matrix is applied by the backend (behind <c>EnforceAccessMatrix</c>), not only shown by the UI.</summary>
public sealed class ContractAccessMatrixTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Manager = Guid.NewGuid();
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Member = Guid.NewGuid();
    private static readonly Guid Outsider = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 10, 3);

    // ------------------------------------------------------------------ the policy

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

    private sealed class FakeSettings(AccessMatrixDto contracts, AccessMatrixDto invoices) : IGovernanceSettingsService
    {
        public Task<Result<GovernanceSettingsDto>> GetAsync(Guid tenantId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Result<GovernanceSettingsDto>> SaveAsync(Guid tenantId, GovernanceSettingsDto settings, CancellationToken ct) => throw new NotSupportedException();
        public Task<Result<IReadOnlyList<ProjectGovernanceSettingsDto>>> ListProjectSettingsAsync(Guid tenantId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Result<ProjectGovernanceSettingsDto>> GetProjectAsync(Guid tenantId, Guid projectId, CancellationToken ct) =>
            Task.FromResult(Result.Success(new ProjectGovernanceSettingsDto(projectId, null, contracts, invoices)));
        public Task<Result<ProjectGovernanceSettingsDto>> SaveProjectAsync(Guid tenantId, Guid projectId, SaveProjectGovernanceSettingsRequest request, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeMembership(params Guid[] users) : IProjectMembershipReader
    {
        public Guid ProjectId { get; set; }
        public Task<IReadOnlySet<Guid>> ListProjectIdsForUserAsync(Guid tenantId, Guid userId, CancellationToken ct) =>
            Task.FromResult<IReadOnlySet<Guid>>(users.Contains(userId) ? new HashSet<Guid> { ProjectId } : new HashSet<Guid>());
    }

    private static Project NewProject()
    {
        var project = new Project(Guid.NewGuid(), Tenant, "P", "P", ProjectType.Waterfall, Manager, Owner);
        project.UpdateDetails("P", "P", Manager, Owner, null, null, null, null, null, null, null, null, null, null, null);
        return project;
    }

    private static GovernanceContractAccessPolicy Policy(Project project, Guid? user, string[] permissions, AccessMatrixDto? contracts = null, AccessMatrixDto? invoices = null) =>
        new(new FakeSettings(contracts ?? new AccessMatrixDto(), invoices ?? new AccessMatrixDto()), new FakeProjects(project),
            new SignedIn(user, permissions), new FakeMembership(Member) { ProjectId = project.Id });

    [Fact]
    public async Task Default_matrix_lets_admin_manager_owner_and_team_see_and_admin_and_manager_manage()
    {
        var project = NewProject();
        foreach (var (user, permissions, canView, canManage) in new (Guid, string[], bool, bool)[]
        {
            (Admin, [ProjectPermissions.ManageAll], true, true),
            (Manager, [], true, true),
            (Owner, [], true, true),
            (Member, [], true, false),
            (Outsider, [], false, false),
        })
        {
            var policy = Policy(project, user, permissions);
            Assert.Equal(canView, await policy.CanViewAsync(project.Id, ContractAccessArea.Contract, default));
            Assert.Equal(canManage, await policy.CanManageAsync(project.Id, ContractAccessArea.Contract, default));
        }
    }

    [Fact]
    public async Task Switched_off_cells_are_refused_and_managing_includes_seeing()
    {
        var project = NewProject();
        var matrix = new AccessMatrixDto(ViewByAdmin: false, ViewByPM: false, ViewByTeam: false, ManageByAdmin: false, ManageByPM: true);

        var manager = Policy(project, Manager, [], matrix);
        Assert.True(await manager.CanManageAsync(project.Id, ContractAccessArea.Contract, default));
        Assert.True(await manager.CanViewAsync(project.Id, ContractAccessArea.Contract, default)); // may manage, so may see

        var admin = Policy(project, Admin, [ProjectPermissions.ManageAll], matrix);
        Assert.False(await admin.CanViewAsync(project.Id, ContractAccessArea.Contract, default));
        Assert.False(await admin.CanManageAsync(project.Id, ContractAccessArea.Contract, default));

        Assert.False(await Policy(project, Member, [], matrix).CanViewAsync(project.Id, ContractAccessArea.Contract, default));
    }

    [Fact]
    public async Task Contracts_and_invoices_have_their_own_matrix()
    {
        var project = NewProject();
        var closed = new AccessMatrixDto(false, false, false, false, false);
        var policy = Policy(project, Member, [], new AccessMatrixDto(), closed);

        Assert.True(await policy.CanViewAsync(project.Id, ContractAccessArea.Contract, default));
        Assert.False(await policy.CanViewAsync(project.Id, ContractAccessArea.Invoice, default));
    }

    [Fact]
    public async Task No_signed_in_user_and_an_unknown_project_are_not_restricted_and_another_tenants_project_is()
    {
        var project = NewProject();
        Assert.True(await Policy(project, null, []).CanManageAsync(project.Id, ContractAccessArea.Contract, default));
        Assert.True(await Policy(project, Outsider, []).CanViewAsync(Guid.NewGuid(), ContractAccessArea.Contract, default));

        var foreign = new Project(Guid.NewGuid(), Guid.NewGuid(), "F", "F", ProjectType.Waterfall, Manager, Owner);
        Assert.False(await Policy(foreign, Manager, []).CanViewAsync(foreign.Id, ContractAccessArea.Contract, default));
    }

    // ------------------------------------------------------------------ the contract services

    private sealed class Policy_(Func<Guid, ContractAccessArea, bool> view, Func<Guid, ContractAccessArea, bool> manage) : IContractAccessPolicy
    {
        public Task<bool> CanViewAsync(Guid projectId, ContractAccessArea area, CancellationToken ct) => Task.FromResult(view(projectId, area));
        public Task<bool> CanManageAsync(Guid projectId, ContractAccessArea area, CancellationToken ct) => Task.FromResult(manage(projectId, area));
    }

    private sealed class NoApproval : IApprovalRequester
    {
        public Task<ApprovalRequestOutcome> RequestApprovalAsync(ApprovalSubject subject, CancellationToken ct) => Task.FromResult(ApprovalRequestOutcome.NotConfigured);
    }

    private sealed class Services
    {
        public ContractService Contracts { get; }
        public ContractAddendumService Addenda { get; }
        public ContractInvoiceService Invoices { get; }

        public Services(ContractsDbContext db, IContractAccessPolicy? policy, bool enforce)
        {
            var repository = new ContractRepository(db);
            var guard = new ContractAccessGuard(repository, policy, new ContractsOptions { EnforceAccessMatrix = enforce });
            Contracts = new ContractService(repository, db, new NoApproval(), guard);
            Addenda = new ContractAddendumService(repository, db, new NoApproval(), guard);
            Invoices = new ContractInvoiceService(repository, db, new NoApproval(), guard);
        }
    }

    private static ContractsDbContext NewDb(string name) =>
        new(new DbContextOptionsBuilder<ContractsDbContext>().UseInMemoryDatabase(name).Options);

    private static async Task<(Guid Contract, Guid Invoice)> SeedAsync(ContractsDbContext db, Guid project)
    {
        var open = new Services(db, null, enforce: false);
        var contract = (await open.Contracts.CreateAsync(new CreateContractRequest(Tenant, project, "1", "Road", "Acme", null, Day, Day, Day.AddDays(10), 1000m), default)).Value!;
        Assert.True((await open.Contracts.SubmitForApprovalAsync(contract.Id, default)).IsSuccess); // no workflow: approved at once
        Assert.True((await open.Contracts.ChangeStatusAsync(contract.Id, new ChangeContractStatusRequest(ContractStatus.Active), default)).IsSuccess);
        var invoice = (await open.Invoices.CreateAsync(contract.Id, new CreateContractInvoiceRequest(Tenant, "I1", Day, 100m, null), default)).Value!;
        return (contract.Id, invoice.Id);
    }

    [Fact]
    public async Task With_the_rule_off_or_no_policy_everything_stays_open()
    {
        var db = NewDb(nameof(With_the_rule_off_or_no_policy_everything_stays_open));
        var project = Guid.NewGuid();
        var (contract, _) = await SeedAsync(db, project);
        var denyAll = new Policy_((_, _) => false, (_, _) => false);

        Assert.True((await new Services(db, denyAll, enforce: false).Contracts.GetAsync(contract, default)).IsSuccess); // option off
        Assert.True((await new Services(db, null, enforce: true).Contracts.GetAsync(contract, default)).IsSuccess);     // no policy installed
    }

    [Fact]
    public async Task With_the_rule_on_a_closed_project_refuses_every_read_and_write_with_forbidden()
    {
        var db = NewDb(nameof(With_the_rule_on_a_closed_project_refuses_every_read_and_write_with_forbidden));
        var project = Guid.NewGuid();
        var (contract, invoice) = await SeedAsync(db, project);
        var services = new Services(db, new Policy_((_, _) => false, (_, _) => false), enforce: true);

        var refusals = new[]
        {
            (await services.Contracts.ListByProjectAsync(project, default)).Error,
            (await services.Contracts.GetAsync(contract, default)).Error,
            (await services.Contracts.GetProjectSummaryAsync(project, default)).Error,
            (await services.Contracts.CreateAsync(new CreateContractRequest(Tenant, project, "2", "x", "y", null, Day, Day, Day.AddDays(5), 5m), default)).Error,
            (await services.Contracts.UpdateAsync(contract, new UpdateContractRequest("1", "Road", "Acme", null, Day, Day, Day.AddDays(10), 1000m), default)).Error,
            (await services.Contracts.SubmitForApprovalAsync(contract, default)).Error,
            (await services.Contracts.DeleteAsync(contract, default)).Error,
            (await services.Addenda.ListAsync(contract, default)).Error,
            (await services.Addenda.CreateAsync(contract, new CreateContractAddendumRequest(Tenant, "A", null, Day, 1m, 0), default)).Error,
            (await services.Invoices.ListAsync(contract, default)).Error,
            (await services.Invoices.CreateAsync(contract, new CreateContractInvoiceRequest(Tenant, "I2", Day, 5m, null), default)).Error,
            (await services.Invoices.SubmitForApprovalAsync(contract, invoice, default)).Error,
            (await services.Invoices.DeleteAsync(contract, invoice, default)).Error,
        };

        Assert.All(refusals, error => Assert.Equal("forbidden", error.Code));
        Assert.True((await new Services(db, null, enforce: false).Contracts.GetAsync(contract, default)).IsSuccess); // nothing was changed
        Assert.Single((await new Services(db, null, enforce: false).Invoices.ListAsync(contract, default)).Value!);
    }

    [Fact]
    public async Task A_viewer_who_may_not_manage_can_read_but_not_change()
    {
        var db = NewDb(nameof(A_viewer_who_may_not_manage_can_read_but_not_change));
        var project = Guid.NewGuid();
        var (contract, invoice) = await SeedAsync(db, project);
        var services = new Services(db, new Policy_((_, _) => true, (_, _) => false), enforce: true);

        Assert.True((await services.Contracts.GetAsync(contract, default)).IsSuccess);
        Assert.True((await services.Invoices.ListAsync(contract, default)).IsSuccess);
        Assert.Equal("forbidden", (await services.Invoices.DeleteAsync(contract, invoice, default)).Error.Code);
    }

    [Fact]
    public async Task The_batch_list_leaves_out_closed_projects_and_hides_invoices_when_only_they_are_closed()
    {
        var db = NewDb(nameof(The_batch_list_leaves_out_closed_projects_and_hides_invoices_when_only_they_are_closed));
        var open = Guid.NewGuid();
        var closed = Guid.NewGuid();
        var noInvoices = Guid.NewGuid();
        await SeedAsync(db, open);
        await SeedAsync(db, closed);
        await SeedAsync(db, noInvoices);
        var policy = new Policy_(
            (project, area) => project == open || (project == noInvoices && area == ContractAccessArea.Contract),
            (_, _) => false);

        var listed = (await new Services(db, policy, enforce: true).Contracts.ListForProjectsAsync(new ListContractsForProjectsRequest([open, closed, noInvoices]), default)).Value!;

        Assert.Equal(2, listed.Count);
        Assert.DoesNotContain(listed, d => d.Contract.ProjectId == closed);
        Assert.Single(listed.Single(d => d.Contract.ProjectId == open).Invoices);
        Assert.Empty(listed.Single(d => d.Contract.ProjectId == noInvoices).Invoices);

        // The same holds for one contract read on its own.
        var oneContract = listed.Single(d => d.Contract.ProjectId == noInvoices).Contract.Id;
        Assert.Empty((await new Services(db, policy, enforce: true).Contracts.GetAsync(oneContract, default)).Value!.Invoices);
    }
}
