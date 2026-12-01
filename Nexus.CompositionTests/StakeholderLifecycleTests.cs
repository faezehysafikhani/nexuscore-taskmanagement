using Microsoft.EntityFrameworkCore;
using Nexus.ProjectManagement.StakeholderManagement.Application;
using Nexus.ProjectManagement.StakeholderManagement.Application.Dtos;
using Nexus.ProjectManagement.StakeholderManagement.Application.EventHandlers;
using Nexus.ProjectManagement.StakeholderManagement.Domain;
using Nexus.ProjectManagement.StakeholderManagement.Infrastructure;
using NexusCore.Application.Approvals;
using Xunit;

namespace Nexus.CompositionTests;

/// <summary>A stakeholder's whole life with an approval workflow installed: made, edited, sent, locked while pending, decided, deleted.</summary>
public sealed class StakeholderLifecycleTests
{
    private sealed class Workflow : IApprovalRequester
    {
        public Task<ApprovalRequestOutcome> RequestApprovalAsync(ApprovalSubject subject, CancellationToken ct) => Task.FromResult(ApprovalRequestOutcome.Submitted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Made_edited_sent_locked_then_decided_and_deleted(bool approved)
    {
        var tenant = Guid.NewGuid();
        var project = Guid.NewGuid();
        var db = new StakeholderManagementDbContext(new DbContextOptionsBuilder<StakeholderManagementDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var service = new StakeholderService(new StakeholderRepository(db), db, new Workflow(), new StakeholderSettingsRepository(db));

        var made = await service.CreateAsync(new CreateStakeholderRequest(tenant, project, "Ministry", false, null, null, PowerLevel.High, InterestLevel.High, null, null), default);
        Assert.True(made.IsSuccess);
        var id = made.Value!.Id;
        Assert.True((await service.UpdateAsync(id, new UpdateStakeholderRequest("Ministry of Roads", false, "Reports", null, PowerLevel.High, InterestLevel.Low, null, null), default)).IsSuccess);

        Assert.True((await service.SubmitForApprovalAsync(id, default)).IsSuccess);
        Assert.Equal("approval.already_pending", (await service.SubmitForApprovalAsync(id, default)).Error.Code);
        Assert.False((await service.UpdateAsync(id, new UpdateStakeholderRequest("Edited while pending", false, null, null, PowerLevel.High, InterestLevel.Low, null, null), default)).IsSuccess);

        if (approved)
        {
            await new StakeholderApprovalGrantedHandler(new StakeholderRepository(db), db).HandleAsync(new ApprovalGranted("Stakeholder", id, tenant, null, null), default);
        }
        else
        {
            await new StakeholderApprovalRejectedHandler(new StakeholderRepository(db), db).HandleAsync(new ApprovalRejected("Stakeholder", id, tenant, null, null), default);
        }

        Assert.True((await service.UpdateAsync(id, new UpdateStakeholderRequest("After decision", false, null, null, PowerLevel.High, InterestLevel.Low, null, null), default)).IsSuccess);
        Assert.True((await service.DeleteAsync(id, default)).IsSuccess);
        Assert.Equal("not_found", (await service.GetAsync(id, default)).Error.Code);
    }
}
