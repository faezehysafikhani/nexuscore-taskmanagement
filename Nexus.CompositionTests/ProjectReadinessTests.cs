using Microsoft.EntityFrameworkCore;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Domain;
using Nexus.ProjectManagement.RiskManagement.Application;
using Nexus.ProjectManagement.RiskManagement.Application.Dtos;
using Nexus.ProjectManagement.RiskManagement.Infrastructure;
using NexusCore.Application.Approvals;
using Nexus.ProjectManagement.Core.Application.Dtos;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

/// <summary>
/// The business lock on a new project's other sections: they open only once the FIRST charter is approved. Saving a draft, having an id,
/// being sent, or a first step approved does not open them; a project whose approved charter is being amended stays open.
/// </summary>
public sealed class ProjectReadinessTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private sealed class Projects(Project? project) : IProjectRepository
    {
        public Task<Project?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(project);
        public Task<PagedResult<Project>> ListAsync(ListProjectsRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> CodeExistsAsync(Guid tenantId, string code, Guid? excludeId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task AddAsync(Project project, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class NoApproval : IApprovalRequester
    {
        public Task<ApprovalRequestOutcome> RequestApprovalAsync(ApprovalSubject subject, CancellationToken ct) => Task.FromResult(ApprovalRequestOutcome.NotConfigured);
    }

    private static Project NewProject() => new(Guid.NewGuid(), Tenant, "P", "P1", ProjectType.Waterfall);

    [Fact]
    public async Task ANewDraftProject_IsLocked_AndItsSectionsRefuseWithTheStableCode()
    {
        var project = NewProject();
        var gate = new ProjectReadinessGate(new Projects(project));
        Assert.Equal("project.charter_not_approved", (await gate.RequireOperationalAsync(project.Id, default))!.Code);

        var db = new RiskManagementDbContext(new DbContextOptionsBuilder<RiskManagementDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var risks = new RiskService(new RiskRepository(db), db, new NoApproval(), new RiskSettingsRepository(db), readiness: gate);
        var refused = await risks.CreateAsync(new CreateRiskRequest(Tenant, project.Id, "Supplier delay", 3, 3, 3, "x", null), default);
        Assert.False(refused.IsSuccess);
        Assert.Equal("project.charter_not_approved", refused.Error.Code);
        Assert.Empty(await db.Risks.ToListAsync());

        project.Approve();
        Assert.True((await risks.CreateAsync(new CreateRiskRequest(Tenant, project.Id, "Supplier delay", 3, 3, 3, "x", null), default)).IsSuccess);
    }

    [Fact]
    public async Task SentForApproval_OrAFirstStepApproved_StillLocked_AndRejectedStaysLocked()
    {
        var project = NewProject();
        var gate = new ProjectReadinessGate(new Projects(project));

        project.MarkPendingApproval(); // sent: the run is with the approvers (a middle step being approved changes nothing on the project)
        Assert.NotNull(await gate.RequireOperationalAsync(project.Id, default));

        project.Reject();
        Assert.NotNull(await gate.RequireOperationalAsync(project.Id, default));

        project.ResetApproval();
        Assert.NotNull(await gate.RequireOperationalAsync(project.Id, default));
    }

    [Fact]
    public async Task AfterTheFinalApproval_OrADirectApprovalWithNoWorkflow_TheProjectOpens()
    {
        var project = NewProject();
        var gate = new ProjectReadinessGate(new Projects(project));
        project.MarkPendingApproval();
        project.Approve(); // ApprovalGranted of the last step; the no-workflow path calls the same Approve
        Assert.Null(await gate.RequireOperationalAsync(project.Id, default));
    }

    [Fact]
    public async Task AnApprovedCharterBeingAmended_DoesNotLockTheRunningProject()
    {
        var project = NewProject();
        project.Approve();
        project.MarkPendingApproval(); // an amendment of the approved charter is with the approvers
        var gate = new ProjectReadinessGate(new Projects(project));
        Assert.Null(await gate.RequireOperationalAsync(project.Id, default));

        project.Reject(); // ... and refused: still a running project
        Assert.Null(await gate.RequireOperationalAsync(project.Id, default));
    }

    [Fact]
    public async Task AnUnknownProject_IsLeftToTheServicesOwnNotFound_AndNoGateMeansNoLock()
    {
        Assert.Null(await new ProjectReadinessGate(new Projects(null)).RequireOperationalAsync(Guid.NewGuid(), default));
        Assert.Null(await ((IProjectReadinessGate?)null).EnsureOperationalAsync(Guid.NewGuid(), default));
    }
}
