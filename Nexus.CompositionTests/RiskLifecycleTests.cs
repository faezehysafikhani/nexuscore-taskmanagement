using Microsoft.EntityFrameworkCore;
using Nexus.ProjectManagement.RiskManagement.Application;
using Nexus.ProjectManagement.RiskManagement.Application.Dtos;
using Nexus.ProjectManagement.RiskManagement.Application.EventHandlers;
using Nexus.ProjectManagement.RiskManagement.Domain;
using Nexus.ProjectManagement.RiskManagement.Infrastructure;
using NexusCore.Application.Approvals;
using Xunit;

namespace Nexus.CompositionTests;

/// <summary>A risk's whole life with an approval workflow installed: made, edited, sent, locked while pending, decided, deleted.</summary>
public sealed class RiskLifecycleTests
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
        var db = new RiskManagementDbContext(new DbContextOptionsBuilder<RiskManagementDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var service = new RiskService(new RiskRepository(db), db, new Workflow(), new RiskSettingsRepository(db));

        var made = await service.CreateAsync(new CreateRiskRequest(tenant, project, "Supplier delay", 3, 3, 3, null, null), default);
        Assert.True(made.IsSuccess);
        var id = made.Value!.Id;
        Assert.True((await service.UpdateAsync(id, new UpdateRiskRequest("Supplier delay 2", 4, 3, 3, "Plan B", null), default)).IsSuccess);

        Assert.True((await service.SubmitForApprovalAsync(id, default)).IsSuccess);
        Assert.Equal("approval.already_pending", (await service.SubmitForApprovalAsync(id, default)).Error.Code);
        Assert.False((await service.UpdateAsync(id, new UpdateRiskRequest("Edited while pending", 4, 3, 3, null, null), default)).IsSuccess);
        Assert.False((await service.ChangeResponseStatusAsync(id, new ChangeRiskResponseStatusRequest(RiskResponseStatus.InProgress), default)).IsSuccess);

        if (approved)
        {
            await new RiskApprovalGrantedHandler(new RiskRepository(db), db).HandleAsync(new ApprovalGranted("Risk", id, tenant, null, null), default);
            Assert.True((await service.ChangeResponseStatusAsync(id, new ChangeRiskResponseStatusRequest(RiskResponseStatus.InProgress), default)).IsSuccess);
        }
        else
        {
            await new RiskApprovalRejectedHandler(new RiskRepository(db), db).HandleAsync(new ApprovalRejected("Risk", id, tenant, null, null), default);
            Assert.True((await service.UpdateAsync(id, new UpdateRiskRequest("Fixed after rejection", 4, 3, 3, null, null), default)).IsSuccess);
        }

        Assert.True((await service.DeleteAsync(id, default)).IsSuccess);
        Assert.Equal("not_found", (await service.GetAsync(id, default)).Error.Code);
    }
}
