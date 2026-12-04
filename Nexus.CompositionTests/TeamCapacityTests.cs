using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nexus.Integrations.TeamCapacity;
using Nexus.Organization.Domain;
using Nexus.Organization.Infrastructure;
using Nexus.OrgStructure.Application;
using Nexus.OrgStructure.Application.Dtos;
using Nexus.OrgStructure.Infrastructure;
using Nexus.TaskManagement.Application;
using Nexus.TaskManagement.Domain;
using Nexus.TaskManagement.Infrastructure;
using NexusCore.Application;
using NexusCore.Application.Identity.Interfaces;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

/// <summary>Team capacity is commercial-only: the route exists only where the host turns TeamCapacity on.</summary>
public sealed class TeamCapacityGatingTests
{
    private static IReadOnlyList<string> Routes(bool editionService, params (string Key, string Value)[] values)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value));
        if (editionService)
        {
            builder.Services.AddApplication();
        }

        // Only so the route can be listed (its parameters are resolved from services); never called.
        builder.Services.AddScoped<ITeamCapacityService, NoCapacity>();
        builder.Services.AddScoped<ICurrentUserContext, NoUser>();
        var app = builder.Build();
        app.MapTeamCapacityEndpoints();
        return ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Select(endpoint => (endpoint.RoutePattern.RawText ?? "").TrimEnd('/'))
            .Where(route => route.StartsWith("/api/team-capacity", StringComparison.Ordinal)).ToList();
    }

    [Fact]
    public void AHostWithoutTheEdition_MapsNothing() => Assert.Empty(Routes(editionService: true));

    [Fact]
    public void AHostWithNoEditionServiceAtAll_MapsNothing_EvenWithTheCommercialSetting() =>
        Assert.Empty(Routes(editionService: false, ("Edition:Commercial", "true")));

    [Fact]
    public void TheCommercialHost_MapsIt() => Assert.Equal(["/api/team-capacity"], Routes(true, ("Edition:Commercial", "true")));

    [Fact]
    public void ItCanBeGivenOnItsOwn_OrSwitchedOffOnACommercialHost()
    {
        Assert.Equal(["/api/team-capacity"], Routes(true, ("Edition:Features:TeamCapacity", "true")));
        Assert.Empty(Routes(true, ("Edition:Commercial", "true"), ("Edition:Features:TeamCapacity", "false")));
    }

    private sealed class NoCapacity : ITeamCapacityService
    {
        public Task<Result<TeamCapacityDto>> GetAsync(Guid tenantId, Guid userId, TeamCapacityQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class NoUser : ICurrentUserContext
    {
        public Guid? UserId => null;
        public Guid? TenantId => null;
        public string? Email => null;
        public string? IpAddress => null;
    }
}

/// <summary>What each person below a manager carries, and the room they have left.</summary>
public sealed class TeamCapacityTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid OtherTenant = Guid.NewGuid();
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3.5));
    private const int Week = TimesheetService.DefaultWeeklyCapacityMinutes;

    // boss (company head) <- deputyHead (manages the deputy) <- expert; outsider has no place in the structure.
    private readonly Guid _boss = Guid.NewGuid(), _deputyHead = Guid.NewGuid(), _expert = Guid.NewGuid(), _outsider = Guid.NewGuid();
    private readonly string _db = Guid.NewGuid().ToString();
    private readonly Users _users = new();

    private async Task SeedAsync()
    {
        foreach (var (id, name) in new[] { (_boss, "رئیس"), (_deputyHead, "معاون"), (_expert, "کارشناس"), (_outsider, "بیرونی") })
        {
            _users.Add(new UserContact(id, Tenant, name, null, null, null, null, false, true));
        }

        var structure = OrgStructure();
        var unitsDb = new OrganizationDbContext(new DbContextOptionsBuilder<OrganizationDbContext>().UseInMemoryDatabase("org-" + _db).Options);
        var deputy = new OrganizationUnit(Guid.NewGuid(), Tenant, "معاونت", _deputyHead);
        unitsDb.OrganizationUnits.Add(deputy);
        await unitsDb.SaveChangesAsync();
        var company = (await structure.CreateCompanyAsync(Tenant, new CreateCompanyRequest("شرکت", "C1", null), default)).Value!.Id;
        await structure.LinkUnitAsync(Tenant, deputy.Id, new LinkUnitRequest(company), default);
        var head = (await structure.CreatePositionAsync(Tenant, new CreatePositionRequest("رئیس کل", null, [company]), default)).Value!.Id;
        var expertPosition = (await structure.CreatePositionAsync(Tenant, new CreatePositionRequest("کارشناس", head, [company]), default)).Value!.Id;
        Assert.True((await structure.SetAssignmentAsync(Tenant, _boss, new SetUserAssignmentRequest(company, null, head, null), default)).IsSuccess);
        await structure.SetAssignmentAsync(Tenant, _deputyHead, new SetUserAssignmentRequest(company, deputy.Id, null, null), default);
        Assert.True((await structure.SetAssignmentAsync(Tenant, _expert, new SetUserAssignmentRequest(company, deputy.Id, expertPosition, null), default)).IsSuccess);

        using var tasks = TasksDb();
        TaskItem Add(string title, int dueInDays, int? estimate, Guid[] responsible, Guid? tenant = null)
        {
            var task = new TaskItem(Guid.NewGuid(), tenant ?? Tenant, title, Today.AddDays(dueInDays), TaskPriority.Medium, false, _outsider);
            task.SetResponsibleUsers(responsible);
            task.SetEstimate(estimate);
            tasks.Tasks.Add(task);
            return task;
        }

        Add("A: 2h", 5, 120, [_expert]);
        var b = Add("B: 1h, half logged", 5, 60, [_expert]);
        Add("C: no estimate", 5, null, [_expert]);
        Add("D: overdue 1h", -2, 60, [_expert]);
        Add("E: shared 4h with the deputy's head", 5, 240, [_expert, _deputyHead]);
        Add("F: finished (ignored)", 5, 600, [_expert]).ChangeStatus(TaskItemStatus.Completed, DateTimeOffset.UtcNow);
        Add("G: archived (ignored)", 5, 600, [_expert]).Archive(_boss, DateTimeOffset.UtcNow);
        Add("H: another organization (ignored)", 5, 600, [_expert], OtherTenant);
        Add("I: the boss's own (never counted)", 5, 600, [_boss]);
        tasks.TimeEntries.Add(new TimeEntry(Guid.NewGuid(), Tenant, b.Id, _expert, Today, 30, null, TimeEntrySource.Manual));
        await tasks.SaveChangesAsync();
    }

    private static TeamCapacityQuery Query(bool indirect = true, int weeks = 1, int? weekly = null) => new(indirect, weeks, weekly);

    [Fact]
    public async Task AManager_SeesOnlyTheirSubordinates_WithWhatEachCarries()
    {
        await SeedAsync();
        var result = (await Service().GetAsync(Tenant, _boss, Query(), default)).Value!;

        // Never the manager themself, the outsider, or anyone of another organization.
        Assert.Equal(new[] { _deputyHead, _expert }.Order(), result.People.Select(p => p.UserId).Order());
        var expert = result.People.Single(p => p.UserId == _expert);
        Assert.Equal(5, expert.OpenTasks);            // A, B, C, D, E
        Assert.Equal(1, expert.OverdueTasks);         // D
        Assert.Equal(1, expert.UnestimatedTasks);     // C
        Assert.Equal(120 + 30 + 0 + 60 + 120, expert.RemainingMinutes); // B has 30 logged; E's 4h is shared with the deputy's head
        Assert.Equal(Week, expert.CapacityMinutes);
        Assert.Equal(Week - 330, expert.FreeMinutes);
        Assert.Equal(Math.Round(330.0 / Week, 2), expert.Utilization);
        Assert.Equal("کارشناس", expert.PositionTitle);
        Assert.Equal(2, expert.Depth);

        var deputy = result.People.Single(p => p.UserId == _deputyHead);
        Assert.Equal((1, 120, 1), (deputy.OpenTasks, deputy.RemainingMinutes, deputy.Depth));
        // The one with the most room comes first.
        Assert.Equal(_deputyHead, result.People[0].UserId);
    }

    [Fact]
    public async Task DirectOnly_LeavesOutThePeopleFurtherDown()
    {
        await SeedAsync();
        var result = (await Service().GetAsync(Tenant, _boss, Query(indirect: false), default)).Value!;
        Assert.Equal([_deputyHead], result.People.Select(p => p.UserId));
    }

    [Fact]
    public async Task ThoseWithNobodyBelowThem_OrNoPlaceAtAll_SeeAnEmptyList()
    {
        await SeedAsync();
        Assert.Empty((await Service().GetAsync(Tenant, _expert, Query(), default)).Value!.People);
        Assert.Empty((await Service().GetAsync(Tenant, _outsider, Query(), default)).Value!.People);
        // Another organization's id finds nobody of this one.
        Assert.Empty((await Service().GetAsync(OtherTenant, _boss, Query(), default)).Value!.People);
    }

    [Fact]
    public async Task WeeksAndWeeklyCapacity_ScaleTheRoom()
    {
        await SeedAsync();
        var result = (await Service().GetAsync(Tenant, _boss, Query(weeks: 3, weekly: 1000), default)).Value!;
        var expert = result.People.Single(p => p.UserId == _expert);
        Assert.Equal((3, 1000, 3000, 3000 - 330), (result.Weeks, result.WeeklyCapacityMinutes, expert.CapacityMinutes, expert.FreeMinutes));

        // No capacity at all: utilization is unknown, not a division by zero.
        var none = (await Service().GetAsync(Tenant, _boss, Query(weekly: 0), default)).Value!;
        Assert.All(none.People, p => Assert.Null(p.Utilization));
    }

    [Fact]
    public async Task OverCapacity_ShowsAsNegativeRoom()
    {
        await SeedAsync();
        var expert = (await Service().GetAsync(Tenant, _boss, Query(weekly: 200), default)).Value!.People.Single(p => p.UserId == _expert);
        Assert.Equal(200 - 330, expert.FreeMinutes);
        Assert.True(expert.Utilization > 1);
    }

    [Fact]
    public async Task ImpossibleSettings_AreRejected()
    {
        await SeedAsync();
        var service = Service();
        Assert.Equal("validation.error", (await service.GetAsync(Tenant, _boss, Query(weeks: 0), default)).Error.Code);
        Assert.Equal("validation.error", (await service.GetAsync(Tenant, _boss, Query(weeks: 13), default)).Error.Code);
        Assert.Equal("validation.error", (await service.GetAsync(Tenant, _boss, Query(weekly: -1), default)).Error.Code);
        Assert.Equal("validation.error", (await service.GetAsync(Tenant, _boss, Query(weekly: 7 * 24 * 60 + 1), default)).Error.Code);
    }

    // ------------------------------------------------------------------ helpers

    private OrgStructureService OrgStructure()
    {
        var structure = new OrgStructureDbContext(new DbContextOptionsBuilder<OrgStructureDbContext>().UseInMemoryDatabase("orgs-" + _db).Options);
        var units = new OrganizationDbContext(new DbContextOptionsBuilder<OrganizationDbContext>().UseInMemoryDatabase("org-" + _db).Options);
        return new OrgStructureService(new OrgStructureRepository(structure), structure, new OrganizationUnitRepository(units), _users, new OrgChartTeamsAndTitlesTests.NoWorkTeams());
    }

    private TaskManagementDbContext TasksDb() =>
        new(new DbContextOptionsBuilder<TaskManagementDbContext>().UseInMemoryDatabase("tasks-" + _db).Options, new Scope());

    private TeamCapacityService Service() => new(TasksDb(), OrgStructure());

    private sealed class Scope : ITaskAccessScope
    {
        public bool IsRestricted => true;
        public Guid? UserId => null;
        public IReadOnlyList<Guid> GroupIds => [];
        public Task EnsureLoadedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public bool CanManage(TaskItem task) => false;
    }

    private sealed class Users : IUserDirectory
    {
        private readonly List<UserContact> _users = [];
        public void Add(UserContact user) => _users.Add(user);

        public Task<IReadOnlyList<UserContact>> GetUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<UserContact>>(_users.Where(u => userIds.Contains(u.Id)).ToList());

        public Task<IReadOnlyList<UserContact>> GetActiveUsersInTenantAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<UserContact>>(_users.Where(u => u.TenantId == tenantId).ToList());

        public Task<IReadOnlyList<Guid>> GetGroupMemberIdsAsync(Guid groupId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<IReadOnlyList<Guid>> GetGroupIdsOfUserAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Guid>>([]);
    }
}
