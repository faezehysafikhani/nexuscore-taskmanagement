using Microsoft.EntityFrameworkCore;
using Nexus.ProjectManagement.Contracts.Application;
using Nexus.ProjectManagement.Contracts.Application.Dtos;
using Nexus.ProjectManagement.Contracts.Domain;
using Nexus.ProjectManagement.Contracts.Infrastructure;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Application.Dtos;
using Nexus.ProjectManagement.Core.Domain;
using NexusCore.Application.Approvals;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

/// <summary>With <c>EnforceProgressLimit</c>, what is invoiced cannot exceed the contract's amount times the project's actual progress.</summary>
public sealed class InvoiceProgressLimitTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 10, 3);

    private sealed class Progress(decimal actual) : IProjectProgressService
    {
        public Task<Result<IReadOnlyList<ProjectProgressDto>>> GetAsync(Guid tenantId, ProjectProgressRequest request, CancellationToken ct) =>
            Task.FromResult(Result.Success<IReadOnlyList<ProjectProgressDto>>(
                request.ProjectIds.Select(id => new ProjectProgressDto(id, ProjectType.Waterfall, actual, actual, 100m)).ToList()));
    }

    private sealed class NoApproval : IApprovalRequester
    {
        public Task<ApprovalRequestOutcome> RequestApprovalAsync(ApprovalSubject subject, CancellationToken ct) => Task.FromResult(ApprovalRequestOutcome.NotConfigured);
    }

    private static async Task<(ContractInvoiceService Invoices, Guid Contract)> SeedAsync(decimal actual, bool enforce)
    {
        var db = new ContractsDbContext(new DbContextOptionsBuilder<ContractsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var repository = new ContractRepository(db);
        var contracts = new ContractService(repository, db, new NoApproval());
        var contract = (await contracts.CreateAsync(new CreateContractRequest(Tenant, Guid.NewGuid(), "1", "Road", "Acme", null, Day, Day, Day.AddDays(10), 1000m), default)).Value!;
        await contracts.SubmitForApprovalAsync(contract.Id, default);
        await contracts.ChangeStatusAsync(contract.Id, new ChangeContractStatusRequest(ContractStatus.Active), default);
        return (new ContractInvoiceService(repository, db, new NoApproval(), null, new Progress(actual), new ContractsOptions { EnforceProgressLimit = enforce }), contract.Id);
    }

    [Fact]
    public async Task An_invoice_beyond_the_progress_share_is_refused_and_one_within_it_is_made()
    {
        var (invoices, contract) = await SeedAsync(actual: 30m, enforce: true); // 30% of 1000 = 300
        Assert.Equal("conflict", (await invoices.CreateAsync(contract, new CreateContractInvoiceRequest(Tenant, "I1", Day, 301m, null), default)).Error.Code);
        var first = await invoices.CreateAsync(contract, new CreateContractInvoiceRequest(Tenant, "I1", Day, 200m, null), default);
        Assert.True(first.IsSuccess);
        Assert.False((await invoices.CreateAsync(contract, new CreateContractInvoiceRequest(Tenant, "I2", Day, 101m, null), default)).IsSuccess); // 200 + 101 > 300
        Assert.True((await invoices.CreateAsync(contract, new CreateContractInvoiceRequest(Tenant, "I2", Day, 100m, null), default)).IsSuccess);
        Assert.False((await invoices.UpdateAsync(contract, first.Value!.Id, new UpdateContractInvoiceRequest("I1", Day, 250m, null), default)).IsSuccess);
    }

    [Fact]
    public async Task With_the_rule_off_only_the_contract_amount_limits_an_invoice()
    {
        var (invoices, contract) = await SeedAsync(actual: 0m, enforce: false);
        Assert.True((await invoices.CreateAsync(contract, new CreateContractInvoiceRequest(Tenant, "I1", Day, 900m, null), default)).IsSuccess);
    }

    [Fact]
    public async Task A_project_with_no_progress_cannot_be_invoiced_when_the_rule_is_on()
    {
        var (invoices, contract) = await SeedAsync(actual: 0m, enforce: true);
        Assert.False((await invoices.CreateAsync(contract, new CreateContractInvoiceRequest(Tenant, "I1", Day, 1m, null), default)).IsSuccess);
    }
}
