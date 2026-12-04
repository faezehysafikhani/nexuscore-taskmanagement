using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nexus.Integrations.TeamPerformance;
using NexusCore.Domain.Auditing;
using NexusCore.Infrastructure.Persistence;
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

public sealed class TeamPerformanceGatingTests
{
    private static IReadOnlyList<string> Routes(bool editionService, params (string Key, string Value)[] values)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value));
        if (editionService) builder.Services.AddApplication();
        builder.Services.AddScoped<ITeamPerformanceService, Stub>();
        builder.Services.AddScoped<NexusCore.SharedKernel.Interfaces.ICurrentUserContext, NoUser>();
        var app = builder.Build();
        app.MapTeamPerformanceEndpoints();
        return ((IEndpointRouteBuilder)app).DataSources.SelectMany(x => x.Endpoints).OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText ?? "").Where(r => r.StartsWith("/api/team-", StringComparison.Ordinal)).Order().ToList();
    }

    [Fact] public void WithoutTheEdition_NothingIsMapped() => Assert.Empty(Routes(true));
    [Fact] public void WithNoEditionService_NothingIsMapped() => Assert.Empty(Routes(false, ("Edition:Commercial", "true")));
    [Fact] public void TheCommercialHost_MapsBoth() => Assert.Equal(["/api/team-attention", "/api/team-performance"], Routes(true, ("Edition:Commercial", "true")));
    [Fact] public void EachCanBeGivenAlone()
    {
        Assert.Equal(["/api/team-performance"], Routes(true, ("Edition:Features:PerformanceReport", "true")));
        Assert.Equal(["/api/team-attention"], Routes(true, ("Edition:Features:Escalation", "true")));
        Assert.Equal(["/api/team-performance"], Routes(true, ("Edition:Commercial", "true"), ("Edition:Features:Escalation", "false")));
    }

    private sealed class Stub : ITeamPerformanceService
    {
        public Task<NexusCore.SharedKernel.Results.Result<TeamPerformanceDto>> GetPerformanceAsync(Guid t, Guid u, bool i, int d, CancellationToken c) => throw new NotSupportedException();
        public Task<NexusCore.SharedKernel.Results.Result<TeamAttentionDto>> GetAttentionAsync(Guid t, Guid u, bool i, int o, int d, int r, CancellationToken c) => throw new NotSupportedException();
    }

    private sealed class NoUser : NexusCore.SharedKernel.Interfaces.ICurrentUserContext
    {
        public Guid? UserId => null;
        public Guid? TenantId => null;
        public string? Email => null;
        public string? IpAddress => null;
    }
}

/// <summary>How the people below a manager are doing, and what of theirs needs attention.</summary>
public sealed class TeamPerformanceTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid OtherTenant = Guid.NewGuid();
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3.5));
    private readonly Guid _boss = Guid.NewGuid(), _deputyHead = Guid.NewGuid(), _expert = Guid.NewGuid(), _outsider = Guid.NewGuid();
    private readonly string _db = Guid.NewGuid().ToString();
    private readonly Users _users = new();

    public TeamPerformanceTests()
    {
        _core = new NexusCoreDbContext(new DbContextOptionsBuilder<NexusCoreDbContext>().UseInMemoryDatabase("core-" + _db).Options);
    }

    private async Task SeedAsync(Action<TaskManagementDbContext>? more = null)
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
        await structure.SetAssignmentAsync(Tenant, _boss, new SetUserAssignmentRequest(company, null, head, null), default);
        await structure.SetAssignmentAsync(Tenant, _deputyHead, new SetUserAssignmentRequest(company, deputy.Id, null, null), default);
        await structure.SetAssignmentAsync(Tenant, _expert, new SetUserAssignmentRequest(company, deputy.Id, expertPosition, null), default);

        using var tasks = TasksDb();
        more?.Invoke(tasks);
        await tasks.SaveChangesAsync();
    }

    private static TaskItem Make(TaskManagementDbContext db, string title, int dueInDays, Guid who, Guid? tenant = null)
    {
        var task = new TaskItem(Guid.NewGuid(), tenant ?? Tenant, title, Today.AddDays(dueInDays), TaskPriority.Medium, false, Guid.NewGuid());
        task.SetResponsibleUsers([who]);
        task.CreatedAtUtc = DateTimeOffset.UtcNow; // the real context stamps this
        db.Tasks.Add(task);
        return task;
    }

    [Fact]
    public async Task Performance_CountsFinishedWork_OnTimeAndLate_ForOnlyTheSubordinates()
    {
        await SeedAsync(db =>
        {
            Make(db, "on time", dueInDays: 2, _expert).ChangeStatus(TaskItemStatus.Completed, DateTimeOffset.UtcNow);
            Make(db, "late", dueInDays: -3, _expert).ChangeStatus(TaskItemStatus.Completed, DateTimeOffset.UtcNow);
            Make(db, "open overdue", dueInDays: -1, _expert);
            Make(db, "open fine", dueInDays: 4, _expert);
            Make(db, "deputy's", dueInDays: 1, _deputyHead).ChangeStatus(TaskItemStatus.Completed, DateTimeOffset.UtcNow);
            Make(db, "boss's own", dueInDays: 1, _boss).ChangeStatus(TaskItemStatus.Completed, DateTimeOffset.UtcNow);
            Make(db, "another organization", dueInDays: 1, _expert, OtherTenant).ChangeStatus(TaskItemStatus.Completed, DateTimeOffset.UtcNow);
        });

        var result = (await Service().GetPerformanceAsync(Tenant, _boss, true, 30, default)).Value!;
        Assert.Equal(new[] { _deputyHead, _expert }.Order(), result.People.Select(p => p.UserId).Order());
        var expert = result.People.Single(p => p.UserId == _expert);
        Assert.Equal((2, 1, 1, 3.0, 0.5), (expert.Completed, expert.OnTime, expert.Late, expert.AverageDaysLate, expert.OnTimeRate));
        Assert.Equal((2, 1), (expert.OpenNow, expert.OverdueNow));
        var deputy = result.People.Single(p => p.UserId == _deputyHead);
        Assert.Equal((1, 1, 0, null, 1.0), (deputy.Completed, deputy.OnTime, deputy.Late, deputy.AverageDaysLate, deputy.OnTimeRate));
        // The one with overdue work comes first.
        Assert.Equal(_expert, result.People[0].UserId);
    }

    [Fact]
    public async Task Performance_CountsReturnsFromReview_FromTheAuditLog()
    {
        Guid taskId = default;
        await SeedAsync(db => taskId = Make(db, "returned twice", 5, _expert).Id);
        foreach (var action in new[] { "Review rejected - back to work", "Review rejected - back to work", "Status changed" })
        {
            _core.AuditLogs.Add(new AuditLog(Guid.NewGuid(), Tenant, _boss, action, "TaskManagement.Task", taskId.ToString(), null, null));
        }

        _core.AuditLogs.Add(new AuditLog(Guid.NewGuid(), OtherTenant, _boss, "Review rejected - back to work", "TaskManagement.Task", taskId.ToString(), null, null));
        await _core.SaveChangesAsync();
        var expert = (await Service().GetPerformanceAsync(Tenant, _boss, true, 30, default)).Value!.People.Single(p => p.UserId == _expert);
        Assert.Equal(2, expert.ReturnedFromReview);
    }

    [Fact]
    public async Task Performance_DirectOnly_NobodyBelow_AndBadDays()
    {
        await SeedAsync();
        var service = Service();
        Assert.Equal([_deputyHead], (await service.GetPerformanceAsync(Tenant, _boss, false, 30, default)).Value!.People.Select(p => p.UserId));
        Assert.Empty((await service.GetPerformanceAsync(Tenant, _expert, true, 30, default)).Value!.People);
        Assert.Empty((await service.GetPerformanceAsync(Tenant, _outsider, true, 30, default)).Value!.People);
        Assert.Equal("validation.error", (await service.GetPerformanceAsync(Tenant, _boss, true, 6, default)).Error.Code);
        Assert.Equal("validation.error", (await service.GetPerformanceAsync(Tenant, _boss, true, 366, default)).Error.Code);
    }

    [Fact]
    public async Task Attention_ListsOverdueIdleUnstarted_AndLeavesOutWhatIsFine()
    {
        await SeedAsync(db =>
        {
            Make(db, "overdue 5 days", -5, _expert);
            Make(db, "overdue by one", -1, _expert);
            Make(db, "due tomorrow, not started", 1, _expert);
            var busy = Make(db, "fine", 10, _expert);
            busy.ChangeStatus(TaskItemStatus.InProgress, DateTimeOffset.UtcNow);
            Make(db, "forgotten", 20, _expert).CreatedAtUtc = DateTimeOffset.UtcNow.AddDays(-30);
            Make(db, "boss's own overdue", -9, _boss);
            Make(db, "other organization", -9, _expert, OtherTenant);
            Make(db, "finished", -9, _expert).ChangeStatus(TaskItemStatus.Completed, DateTimeOffset.UtcNow);
        });

        var result = (await Service().GetAttentionAsync(Tenant, _boss, true, 2, 7, 3, default)).Value!;
        var byTitle = result.Items.ToDictionary(i => i.Title, i => i.Reason);
        Assert.Equal("overdue", byTitle["overdue 5 days"]);
        Assert.False(byTitle.ContainsKey("overdue by one"));      // under the 2-day threshold
        Assert.Equal("unstarted", byTitle["due tomorrow, not started"]);
        Assert.Equal("idle", byTitle["forgotten"]);
        Assert.False(byTitle.ContainsKey("fine"));
        Assert.DoesNotContain(result.Items, i => i.Title is "boss's own overdue" or "other organization" or "finished");
        Assert.Equal("کارشناس", result.Items.First(i => i.Title == "overdue 5 days").PersonName);
        Assert.Equal(5, result.Items.First(i => i.Title == "overdue 5 days").Days);
        Assert.Equal("overdue", result.Items[0].Reason); // most urgent first
    }

    [Fact]
    public async Task Attention_Rules_AreValidated_AndEmptyWithoutSubordinates()
    {
        await SeedAsync(db => Make(db, "late", -5, _expert));
        var service = Service();
        Assert.Empty((await service.GetAttentionAsync(Tenant, _expert, true, 1, 7, 3, default)).Value!.Items);
        Assert.Equal("validation.error", (await service.GetAttentionAsync(Tenant, _boss, true, 1, 0, 3, default)).Error.Code);
        Assert.Equal("validation.error", (await service.GetAttentionAsync(Tenant, _boss, true, -1, 7, 3, default)).Error.Code);
        Assert.Single((await service.GetAttentionAsync(Tenant, _boss, true, 0, 7, 3, default)).Value!.Items.Where(i => i.Reason == "overdue"));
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

    private readonly NexusCoreDbContext _core;
    private TeamPerformanceService Service() => new(TasksDb(), _core, OrgStructure());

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
