using Microsoft.EntityFrameworkCore;
using Nexus.ProjectManagement.Contracts.Application;
using Nexus.ProjectManagement.Contracts.Domain;
using Nexus.ProjectManagement.Contracts.Infrastructure;
using Nexus.ProjectManagement.Contracts.Permissions;
using Nexus.ProjectManagement.Core.Permissions;
using NexusCore.Application.Identity.Permissions;

namespace Nexus.CompositionTests;

/// <summary>
/// Contracts, addenda and invoices over HTTP, route by route, with project roles on: each route asks for its own permission in the
/// project. Invoices have their own view permission, so "sees the contracts but not the invoices" (what the old access matrix allowed)
/// stays possible.
/// </summary>
public sealed class ContractHttpTests(ProjectRolesEnabledHost host) : IClassFixture<ProjectRolesEnabledHost>
{
    private const string Base = "/api/project-management/contracts";

    /// <summary>Every route Contracts maps, relative to its base (the safety net compares it with what is mapped).</summary>
    public static readonly string[] KnownRoutes =
    [
        "GET /", "POST /for-projects", "GET /summary", "GET /{id:guid}", "POST /", "PUT /{id:guid}", "PUT /{id:guid}/status",
        "DELETE /{id:guid}", "POST /{id:guid}/submit-for-approval",
        "GET /{contractId:guid}/addenda", "POST /{contractId:guid}/addenda", "PUT /{contractId:guid}/addenda/{addendumId:guid}",
        "DELETE /{contractId:guid}/addenda/{addendumId:guid}", "POST /{contractId:guid}/addenda/{addendumId:guid}/submit-for-approval",
        "GET /{contractId:guid}/invoices", "POST /{contractId:guid}/invoices", "PUT /{contractId:guid}/invoices/{invoiceId:guid}",
        "DELETE /{contractId:guid}/invoices/{invoiceId:guid}", "POST /{contractId:guid}/invoices/{invoiceId:guid}/submit-for-approval",
        "PUT /{contractId:guid}/invoices/{invoiceId:guid}/payment",
    ];

    public sealed record Ids(Guid Tenant, Guid Project, Guid Contract, Guid Addendum, Guid Invoice);

    private static readonly DateOnly Day = new(2026, 10, 3);

    private static object Contract(Guid tenant, Guid project, string number) => new
    {
        tenantId = tenant, projectId = project, contractNumber = number, title = "Build", counterparty = "Acme", originalAmount = 1_000_000m,
        signDate = Day, startDate = Day, endDate = Day.AddDays(300),
    };

    private static readonly ProjectRoute<Ids>[] Routes =
    [
        new(ContractPermissions.View, HttpMethod.Get, i => $"{Base}?projectId={i.Project}", _ => null),
        new(ContractPermissions.View, HttpMethod.Post, _ => $"{Base}/for-projects", i => new { projectIds = new[] { i.Project } }, ListsAcrossProjects: true),
        new(ContractPermissions.View, HttpMethod.Get, i => $"{Base}/summary?projectId={i.Project}", _ => null),
        new(ContractPermissions.View, HttpMethod.Get, i => $"{Base}/{i.Contract}", _ => null),
        new(ContractPermissions.View, HttpMethod.Get, i => $"{Base}/{i.Contract}/addenda", _ => null),
        new(ContractPermissions.ViewInvoices, HttpMethod.Get, i => $"{Base}/{i.Contract}/invoices", _ => null),

        new(ContractPermissions.Create, HttpMethod.Post, _ => Base, i => Contract(i.Tenant, i.Project, "C-NEW")),
        new(ContractPermissions.Edit, HttpMethod.Put, i => $"{Base}/{i.Contract}",
            _ => new { contractNumber = "C-1", title = "Changed", counterparty = "Acme", originalAmount = 1_000_000m, signDate = Day, startDate = Day, endDate = Day.AddDays(300) }),
        new(ContractPermissions.Edit, HttpMethod.Put, i => $"{Base}/{i.Contract}/status", _ => new { status = "Active" }),

        new(ContractPermissions.ManageAddenda, HttpMethod.Post, i => $"{Base}/{i.Contract}/addenda",
            i => new { tenantId = i.Tenant, title = "More", addendumDate = Day, amountChange = 10_000m, extensionDays = 0 }),
        new(ContractPermissions.ManageAddenda, HttpMethod.Put, i => $"{Base}/{i.Contract}/addenda/{i.Addendum}",
            _ => new { title = "Changed", addendumDate = Day, amountChange = 20_000m, extensionDays = 0 }),
        new(ContractPermissions.ManageInvoices, HttpMethod.Post, i => $"{Base}/{i.Contract}/invoices",
            i => new { tenantId = i.Tenant, invoiceNumber = "INV-NEW", invoiceDate = Day, amount = 1_000m }),
        new(ContractPermissions.ManageInvoices, HttpMethod.Put, i => $"{Base}/{i.Contract}/invoices/{i.Invoice}",
            _ => new { invoiceNumber = "INV-1", invoiceDate = Day, amount = 2_000m }),
        new(ContractPermissions.RecordPayments, HttpMethod.Put, i => $"{Base}/{i.Contract}/invoices/{i.Invoice}/payment", _ => new { paidAmount = 500m, paymentDate = Day }),

        new(ContractPermissions.Submit, HttpMethod.Post, i => $"{Base}/{i.Contract}/addenda/{i.Addendum}/submit-for-approval", _ => null),
        new(ContractPermissions.Submit, HttpMethod.Post, i => $"{Base}/{i.Contract}/invoices/{i.Invoice}/submit-for-approval", _ => null),
        new(ContractPermissions.Submit, HttpMethod.Post, i => $"{Base}/{i.Contract}/submit-for-approval", _ => null),

        new(ContractPermissions.ManageAddenda, HttpMethod.Delete, i => $"{Base}/{i.Contract}/addenda/{i.Addendum}", _ => null),
        new(ContractPermissions.ManageInvoices, HttpMethod.Delete, i => $"{Base}/{i.Contract}/invoices/{i.Invoice}", _ => null),
        new(ContractPermissions.Delete, HttpMethod.Delete, i => $"{Base}/{i.Contract}", _ => null),
    ];

    private async Task<(Ids Ids, ProjectRolesScene Scene)> SeedAsync(Guid? tenant = null)
    {
        var tenantId = tenant ?? host.Tenant;
        var scene = await ProjectRolesScene.CreateAsync(host, tenantId);
        var admin = await host.UserAsync(tenantId, ProjectPermissions.ManageAll);

        var contract = await ProjectRouteTable.CreatedAsync(host, admin, Base, Contract(tenantId, scene.ProjectId, "C-1"));
        // Without a workflow, sending for approval approves at once; addenda and invoices need an approved contract.
        var approved = await host.SendAsync(admin, HttpMethod.Post, $"{Base}/{contract}/submit-for-approval", null);
        Assert.True(approved.IsSuccessStatusCode, await approved.Content.ReadAsStringAsync());
        var addendum = await ProjectRouteTable.CreatedAsync(host, admin, $"{Base}/{contract}/addenda",
            new { tenantId, title = "Scope", addendumDate = Day, amountChange = 50_000m, extensionDays = 10 });
        var invoice = await ProjectRouteTable.CreatedAsync(host, admin, $"{Base}/{contract}/invoices",
            new { tenantId, invoiceNumber = "INV-1", invoiceDate = Day, amount = 1_000m });
        return (new Ids(tenantId, scene.ProjectId, contract, addendum, invoice), scene);
    }

    private Task AssertRoutesAsync(PmCaller caller, Ids ids, Func<ProjectRoute<Ids>, bool> allowed, string who) =>
        ProjectRouteTable.AssertAsync(host, caller, ids, Routes, allowed, who);

    [Fact]
    public void TheTableCoversEveryRouteAndEveryPermission()
    {
        Assert.Equal(KnownRoutes.Length, Routes.Length);
        Assert.Equal(ContractPermissions.All.Select(p => p.Name).Order(), Routes.Select(r => r.Permission).Distinct().Order());
        Assert.All(ContractPermissions.All, permission => Assert.Equal(PermissionScope.Project, permission.Scope));
    }

    [Fact]
    public async Task TheManager_UsesEveryRoute_WithNoOrganizationWidePermission()
    {
        var (ids, scene) = await SeedAsync();

        await AssertRoutesAsync(scene.Manager, ids, _ => true, "manager");
    }

    [Fact]
    public async Task ATeamMember_SeesContractsAndInvoices_ButChangesNothing_ByDefault()
    {
        var (ids, scene) = await SeedAsync();

        await AssertRoutesAsync(scene.Member, ids, route => route.Permission is ContractPermissions.View or ContractPermissions.ViewInvoices, "member");
    }

    [Fact]
    public async Task APersonWithNoRole_AndSomeoneHoldingEveryPermissionOrganizationWide_AreRefusedEverywhere()
    {
        var (ids, scene) = await SeedAsync();
        var claimOnly = await host.UserAsync(null, ContractPermissions.All.Select(p => p.Name).ToArray());

        await AssertRoutesAsync(scene.Outsider, ids, _ => false, "outsider");
        await AssertRoutesAsync(claimOnly, ids, _ => false, "organization-wide grant");
    }

    [Fact]
    public async Task EachRoute_NeedsExactlyItsOwnPermission()
    {
        foreach (var held in Routes.Select(r => r.Permission).Distinct())
        {
            var tenant = await host.NewTenantAsync();
            var (ids, scene) = await SeedAsync(tenant);
            await ProjectRouteTable.MemberHoldsOnlyAsync(host, tenant, held);

            await AssertRoutesAsync(scene.Member, ids, route => route.Permission == held, $"member holding only {held}");
        }
    }

    [Fact]
    public async Task WhoMaySeeContractsButNotInvoices_GetsTheContractWithoutItsInvoices()
    {
        var tenant = await host.NewTenantAsync();
        var (ids, scene) = await SeedAsync(tenant);
        await ProjectRouteTable.MemberHoldsOnlyAsync(host, tenant, ContractPermissions.View);

        var detail = await host.JsonAsync(await host.SendAsync(scene.Member, HttpMethod.Get, $"{Base}/{ids.Contract}", null));
        var listed = await host.JsonAsync(await host.SendAsync(scene.Member, HttpMethod.Post, $"{Base}/for-projects", new { projectIds = new[] { ids.Project } }));

        Assert.Equal(0, detail.GetProperty("invoices").GetArrayLength());
        Assert.Equal(0, listed[0].GetProperty("invoices").GetArrayLength());
    }
}

/// <summary>The old per-project access matrix and project roles never both answer: with project roles on, the matrix stands down.</summary>
public sealed class ContractAccessModeTests
{
    private static readonly Guid Project = Guid.NewGuid();

    private sealed class DenyAll : IContractAccessPolicy
    {
        public Task<bool> CanViewAsync(Guid projectId, ContractAccessArea area, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> CanManageAsync(Guid projectId, ContractAccessArea area, CancellationToken ct) => Task.FromResult(false);
    }

    private static ContractAccessGuard Guard(bool projectRoles, ProgrammableProjectRoles roles)
    {
        var db = new ContractsDbContext(new DbContextOptionsBuilder<ContractsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var scopes = new ActivePermissionScopes();
        if (projectRoles)
        {
            scopes.Activate(PermissionScope.Project);
        }

        return new ContractAccessGuard(new ContractRepository(db), new DenyAll(), new ContractsOptions { EnforceAccessMatrix = true },
            roles.Authorizer(), scopes);
    }

    [Fact]
    public async Task WithProjectRolesOff_TheMatrixStillDecides()
    {
        var guard = Guard(projectRoles: false, new ProgrammableProjectRoles { Allow = (_, _) => true });

        Assert.Equal(ContractAccessGuard.Denied, await guard.CheckViewAsync(Project, ContractAccessArea.Contract, default));
        Assert.Equal(ContractAccessGuard.Denied, await guard.CheckManageAsync(Project, ContractAccessArea.Invoice, ContractPermissions.ManageInvoices, default));
    }

    [Fact]
    public async Task WithProjectRolesOn_TheRolesDecide_AndTheMatrixIsIgnored()
    {
        var roles = new ProgrammableProjectRoles { Allow = (_, permission) => permission is ContractPermissions.View or ContractPermissions.RecordPayments };
        var guard = Guard(projectRoles: true, roles);

        Assert.Null(await guard.CheckViewAsync(Project, ContractAccessArea.Contract, default));
        Assert.Equal(ProgrammableProjectRoles.Denied, await guard.CheckViewAsync(Project, ContractAccessArea.Invoice, default));
        Assert.Null(await guard.CheckManageAsync(Project, ContractAccessArea.Invoice, ContractPermissions.RecordPayments, default));
        Assert.Equal(ProgrammableProjectRoles.Denied, await guard.CheckManageAsync(Project, ContractAccessArea.Invoice, ContractPermissions.ManageInvoices, default));
    }
}
