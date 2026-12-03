using Microsoft.EntityFrameworkCore;
using Nexus.ProjectManagement.Deliverables.Application;
using Nexus.ProjectManagement.Deliverables.Application.Dtos;
using Nexus.ProjectManagement.Deliverables.Domain;
using Nexus.ProjectManagement.Deliverables.Infrastructure;
using Nexus.ProjectManagement.Deliverables.Permissions;
using Nexus.ProjectManagement.Kpi.Application;
using Nexus.ProjectManagement.Kpi.Application.Dtos;
using Nexus.ProjectManagement.Kpi.Domain;
using Nexus.ProjectManagement.Kpi.Infrastructure;
using Nexus.ProjectManagement.Kpi.Permissions;
using NexusCore.Application.Identity.Permissions;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

/// <summary>
/// Deliverables and KPIs are decided per project, like the other registers. Neither module references Project Core, so both ask through
/// NexusCore's scoped-permission seam. A KPI may only hang on a deliverable of the project it is created in.
/// </summary>
public sealed class DeliverableKpiProjectPermissionTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private sealed class Fixture
    {
        private readonly ProgrammableProjectRoles _roles = new();

        public DeliverablesDbContext DeliverablesDb { get; } = new(new DbContextOptionsBuilder<DeliverablesDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public KpiDbContext KpiDb { get; } = new(new DbContextOptionsBuilder<KpiDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public Guid ProjectA { get; } = Guid.NewGuid();
        public Guid ProjectB { get; } = Guid.NewGuid();

        public Func<Guid, string, bool> Allow { get => _roles.Allow; set => _roles.Allow = value; }

        public DeliverableService Deliverables { get; }
        public KpiService Kpis { get; }
        public DeliverableService SeedDeliverables { get; }
        public KpiService SeedKpis { get; }

        public Fixture(bool withDecider = true)
        {
            var authorizer = _roles.Authorizer(withDecider);
            Deliverables = new DeliverableService(new DeliverableRepository(DeliverablesDb), DeliverablesDb, authorizer);
            Kpis = new KpiService(new KpiRepository(KpiDb), new DeliverableRepository(DeliverablesDb), KpiDb, authorizer);
            SeedDeliverables = new DeliverableService(new DeliverableRepository(DeliverablesDb), DeliverablesDb);
            SeedKpis = new KpiService(new KpiRepository(KpiDb), new DeliverableRepository(DeliverablesDb), KpiDb);
        }

        public async Task<Guid> DeliverableAsync(Guid project) =>
            (await SeedDeliverables.CreateAsync(new CreateDeliverableRequest(Tenant, project, "Design document", null, null, null, null), default)).Value!.Id;

        public async Task<Guid> KpiAsync(Guid project, Guid deliverable) =>
            (await SeedKpis.CreateAsync(new CreateKpiDefinitionRequest(Tenant, project, deliverable, KpiType.Lag, "On time", null, 95m), default)).Value!.Id;
    }

    // ---------------------------------------------------------------- deliverables

    /// <summary>Every Deliverables operation, with the permission it needs. (No route deletes a deliverable.)</summary>
    private static readonly (string Permission, string Name, Func<Fixture, Guid, Task<Error?>> Run)[] DeliverableOperations =
    [
        (DeliverablePermissions.View, "ListByProject", async (f, _) => ResultErrors.Of(await f.Deliverables.ListByProjectAsync(f.ProjectA, default))),
        (DeliverablePermissions.View, "Get", async (f, id) => ResultErrors.Of(await f.Deliverables.GetAsync(id, default))),
        (DeliverablePermissions.Create, "Create", async (f, _) => ResultErrors.Of(await f.Deliverables.CreateAsync(
            new CreateDeliverableRequest(Tenant, f.ProjectA, "New", null, null, null, null), default))),
        (DeliverablePermissions.Edit, "Update", async (f, id) => ResultErrors.Of(await f.Deliverables.UpdateAsync(
            id, new UpdateDeliverableRequest("Changed", null, null, null, null), default))),
        (DeliverablePermissions.Edit, "ChangeStatus", async (f, id) => ResultErrors.Of(await f.Deliverables.ChangeStatusAsync(
            id, new ChangeDeliverableStatusRequest(DeliverableStatus.InProgress), default))),
    ];

    /// <summary>Every KPI operation, with the permission it needs. Delete is last: it removes the KPI the others use.</summary>
    private static readonly (string Permission, string Name, Func<Fixture, (Guid Kpi, Guid Deliverable), Task<Error?>> Run)[] KpiOperations =
    [
        (KpiPermissions.View, "ListByProject", async (f, _) => ResultErrors.Of(await f.Kpis.ListByProjectAsync(f.ProjectA, null, default))),
        (KpiPermissions.View, "Get", async (f, ids) => ResultErrors.Of(await f.Kpis.GetAsync(ids.Kpi, default))),
        (KpiPermissions.Create, "Create", async (f, ids) => ResultErrors.Of(await f.Kpis.CreateAsync(
            new CreateKpiDefinitionRequest(Tenant, f.ProjectA, ids.Deliverable, KpiType.Lead, "Reviewed", null, null), default))),
        (KpiPermissions.Edit, "Update", async (f, ids) => ResultErrors.Of(await f.Kpis.UpdateAsync(ids.Kpi, new UpdateKpiDefinitionRequest("Changed", null, 90m), default))),
        (KpiPermissions.Delete, "Delete", async (f, ids) => ResultErrors.Of(await f.Kpis.DeleteAsync(ids.Kpi, default))),
    ];

    [Fact]
    public void EveryPermission_IsDeclaredAsDecidedPerProject_AndTheTablesCoverTheOperations()
    {
        Assert.All(DeliverablePermissions.All.Concat(KpiPermissions.All), permission => Assert.Equal(PermissionScope.Project, permission.Scope));
        Assert.Equal(KpiPermissions.All.Select(p => p.Name).Order(), KpiOperations.Select(o => o.Permission).Distinct().Order());
        Assert.Equal(
            DeliverablePermissions.All.Select(p => p.Name).Where(name => name != DeliverablePermissions.Delete).Order(),
            DeliverableOperations.Select(o => o.Permission).Distinct().Order());
    }

    [Fact]
    public async Task WhenTheUserHoldsNothingInTheProject_EveryOperationIsDenied_AndNothingChanges()
    {
        var f = new Fixture();
        var deliverable = await f.DeliverableAsync(f.ProjectA);
        var kpi = await f.KpiAsync(f.ProjectA, deliverable);

        foreach (var (_, name, run) in DeliverableOperations)
        {
            Assert.True(ProgrammableProjectRoles.Denied == await run(f, deliverable), $"Deliverables {name} was not denied");
        }

        foreach (var (_, name, run) in KpiOperations)
        {
            Assert.True(ProgrammableProjectRoles.Denied == await run(f, (kpi, deliverable)), $"KPI {name} was not denied");
        }

        Assert.Equal(1, await f.DeliverablesDb.Set<Deliverable>().CountAsync());
        Assert.Equal(1, await f.KpiDb.Set<KpiDefinition>().CountAsync());
        Assert.Equal("Design document", (await f.SeedDeliverables.GetAsync(deliverable, default)).Value!.Title);
        Assert.Equal(DeliverableStatus.Planned, (await f.SeedDeliverables.GetAsync(deliverable, default)).Value!.Status);
    }

    [Fact]
    public async Task EachDeliverableOperation_NeedsExactlyItsOwnPermission()
    {
        foreach (var held in DeliverablePermissions.All.Select(p => p.Name))
        {
            var f = new Fixture { Allow = (_, asked) => asked == held };
            var deliverable = await f.DeliverableAsync(f.ProjectA);

            foreach (var (needs, name, run) in DeliverableOperations)
            {
                var error = await run(f, deliverable);
                Assert.True((error == ProgrammableProjectRoles.Denied) == (needs != held), $"Deliverables {name} with only {held} held: {error?.Code ?? "allowed"}");
            }
        }
    }

    [Fact]
    public async Task EachKpiOperation_NeedsExactlyItsOwnPermission()
    {
        foreach (var held in KpiPermissions.All.Select(p => p.Name))
        {
            var f = new Fixture { Allow = (_, asked) => asked == held };
            var deliverable = await f.DeliverableAsync(f.ProjectA);
            var kpi = await f.KpiAsync(f.ProjectA, deliverable);

            foreach (var (needs, name, run) in KpiOperations)
            {
                var error = await run(f, (kpi, deliverable));
                Assert.True((error == ProgrammableProjectRoles.Denied) == (needs != held), $"KPI {name} with only {held} held: {error?.Code ?? "allowed"}");
            }
        }
    }

    [Fact]
    public async Task AKpi_CannotHangOnAnotherProjectsDeliverable_EvenWithTheCreatePermissionInBoth()
    {
        var f = new Fixture { Allow = (_, permission) => permission == KpiPermissions.Create };
        var elsewhere = await f.DeliverableAsync(f.ProjectB);
        var here = await f.DeliverableAsync(f.ProjectA);

        var refused = await f.Kpis.CreateAsync(new CreateKpiDefinitionRequest(Tenant, f.ProjectA, elsewhere, KpiType.Lag, "On time", null, null), default);
        var accepted = await f.Kpis.CreateAsync(new CreateKpiDefinitionRequest(Tenant, f.ProjectA, here, KpiType.Lag, "On time", null, null), default);

        Assert.Equal("validation.error", refused.Error.Code);
        Assert.True(accepted.IsSuccess);
        Assert.Equal(1, await f.KpiDb.Set<KpiDefinition>().CountAsync());
    }

    [Fact]
    public async Task APermissionHeldInAnotherProject_DoesNotCount()
    {
        var f = new Fixture();
        f.Allow = (project, _) => project == f.ProjectB;
        var deliverable = await f.DeliverableAsync(f.ProjectA);

        Assert.Equal(ProgrammableProjectRoles.Denied, ResultErrors.Of(await f.Deliverables.GetAsync(deliverable, default)));
        Assert.True((await f.Deliverables.CreateAsync(new CreateDeliverableRequest(Tenant, f.ProjectB, "Elsewhere", null, null, null, null), default)).IsSuccess);
    }

    [Fact]
    public async Task WithNoDeciderInstalled_NothingIsAsked_AndEveryOperationWorksAsBefore()
    {
        var f = new Fixture(withDecider: false);
        var deliverable = await f.DeliverableAsync(f.ProjectA);
        var kpi = await f.KpiAsync(f.ProjectA, deliverable);

        foreach (var (_, name, run) in DeliverableOperations)
        {
            Assert.True(await run(f, deliverable) != ProgrammableProjectRoles.Denied, $"Deliverables {name} was denied with no decider");
        }

        foreach (var (_, name, run) in KpiOperations)
        {
            Assert.True(await run(f, (kpi, deliverable)) != ProgrammableProjectRoles.Denied, $"KPI {name} was denied with no decider");
        }
    }
}
