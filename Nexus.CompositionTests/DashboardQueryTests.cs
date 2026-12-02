using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nexus.Actions.Application;
using Nexus.Actions.Domain;
using Nexus.Actions.Infrastructure;
using Nexus.Portfolio.Application;
using Nexus.Portfolio.Application.Dtos;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Domain;
using Nexus.ProjectManagement.Core.Infrastructure;
using NexusCore.Application.Approvals;

namespace Nexus.CompositionTests;

/// <summary>
/// The management dashboard's numbers, read by the real repositories on a real (SQLite) database, so the filters and group-bys that run
/// in SQL are the ones tested: counts, the day filter, tenant isolation and what a user with limited access may see.
/// </summary>
public sealed class DashboardQueryTests : IDisposable
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid OtherTenant = Guid.NewGuid();
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly Guid Someone = Guid.NewGuid();
    private static readonly Guid Unit = Guid.NewGuid();
    private static readonly Guid Calendar = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 12, 2);

    private readonly SqliteConnection _projectConnection = new("Data Source=:memory:");
    private readonly SqliteConnection _actionConnection = new("Data Source=:memory:");
    private readonly ProjectManagementCoreDbContext _projectDb;
    private readonly ActionsDbContext _actionDb;

    public DashboardQueryTests()
    {
        _projectConnection.Open();
        _actionConnection.Open();
        _projectDb = new ProjectManagementCoreDbContext(new DbContextOptionsBuilder<ProjectManagementCoreDbContext>().UseSqlite(_projectConnection).Options);
        _actionDb = new ActionsDbContext(new DbContextOptionsBuilder<ActionsDbContext>().UseSqlite(_actionConnection).Options);
        _projectDb.Database.EnsureCreated();
        _actionDb.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _projectDb.Dispose();
        _actionDb.Dispose();
        _projectConnection.Dispose();
        _actionConnection.Dispose();
    }

    // ----------------------------------------------------------------- fakes and builders

    private sealed class Grant(VisibilityGrant grant) : IVisibilityProvider
    {
        public Task<VisibilityGrant> GetGrantAsync(Guid tenantId, Guid userId, CancellationToken ct) => Task.FromResult(grant);
    }

    private sealed class Rules(VisibilityRules rules) : IVisibilityRules
    {
        public Task<VisibilityRules> GetAsync(Guid tenantId, CancellationToken ct) => Task.FromResult(rules);
    }

    private sealed class Tracker(Dictionary<Guid, ApprovalRunState> latest) : IApprovalTracker
    {
        public Task<ApprovalRunSnapshot?> GetLatestAsync(ApprovalSubject subject, CancellationToken ct) =>
            Task.FromResult(latest.TryGetValue(subject.SubjectId, out var state) ? new ApprovalRunSnapshot(state, null, null) : null);
        public Task<int> WithdrawAsync(ApprovalSubject subject, CancellationToken ct) => Task.FromResult(0);
    }

    private sealed class NoRequests : IApprovalRequester
    {
        public Task<ApprovalRequestOutcome> RequestApprovalAsync(ApprovalSubject subject, CancellationToken ct) => throw new NotSupportedException();
    }

    private PortfolioDashboardService Service(
        VisibilityGrant? grant = null, VisibilityRules? rules = null, IProjectService? projectService = null) =>
        new(new ProjectRepository(_projectDb), new ActionItemRepository(_actionDb),
            grant is null ? null : [new Grant(grant)], rules is null ? null : new Rules(rules), projectService);

    private static PortfolioQuery AsUser(Guid user, bool viewAll = false, Guid? tenant = null) => new(tenant ?? Tenant, user, viewAll, null, null);

    private static VisibilityGrant Granted(Guid[]? projects = null, Guid[]? actions = null, Guid[]? units = null) =>
        new((projects ?? []).ToHashSet(), (actions ?? []).ToHashSet(), (units ?? []).ToHashSet());

    private Project AddProject(
        string name, Guid? manager = null, Guid? owner = null, Guid? unit = null, DateOnly? start = null, DateOnly? end = null,
        bool approved = true, ProjectStatus? status = null, Guid? tenant = null, ProjectType type = ProjectType.Waterfall, bool archived = false)
    {
        var project = new Project(Guid.NewGuid(), tenant ?? Tenant, name, "C" + Guid.NewGuid().ToString("N")[..8], type, manager, owner);
        project.UpdateDetails(name, project.Code, manager, owner, unit, null, start, end, null, null, null, null, null, null, null);
        if (approved) project.Approve();
        if (status is { } s) project.ChangeStatus(s);
        if (archived) project.Archive();
        _projectDb.Projects.Add(project);
        _projectDb.SaveChanges();
        return project;
    }

    private ActionItem AddAction(
        string title, Guid? owner = null, Guid? responsible = null, Guid? unit = null, DateOnly? start = null, DateOnly? end = null,
        ActionStatus? status = null, Guid? tenant = null, Guid? projectId = null, Guid[]? approvers = null)
    {
        var action = new ActionItem(Guid.NewGuid(), tenant ?? Tenant, title, unit ?? Unit, Calendar, projectId);
        action.UpdateDetails(title, null, owner, responsible, unit ?? Unit, Calendar, projectId, start, end);
        if (status is { } s) action.ChangeStatus(s);
        if (approvers is not null) action.SetApprovers(approvers);
        _actionDb.Actions.Add(action);
        _actionDb.SaveChanges();
        return action;
    }

    // ----------------------------------------------------------------- summary and charts

    [Fact]
    public async Task Summary_CountsInTheDatabase_ActiveIsApprovedAndInProgressOrOnHold_OpenIsEverythingButCompleted()
    {
        AddProject("draft", Me, approved: false);                                     // total, not active
        AddProject("running", Me);                                                    // active
        AddProject("paused", Me, status: ProjectStatus.OnHold);                       // active (on hold counts)
        AddProject("done", Me, status: ProjectStatus.Completed);                      // total, not active
        AddProject("archived", Me, archived: true);                                   // never counted
        AddAction("open", Me, status: ActionStatus.Open);
        AddAction("doing", Me, status: ActionStatus.InProgress);
        AddAction("finished", Me, status: ActionStatus.Completed);
        AddAction("cancelled", Me, status: ActionStatus.Cancelled);                   // not completed: open, as the page counted it

        var summary = (await Service().GetSummaryAsync(AsUser(Me, viewAll: true), default)).Value!;

        Assert.Equal(4, summary.TotalProjects);
        Assert.Equal(2, summary.ActiveProjects);
        Assert.Equal(50, summary.ActiveProjectsPercent);
        Assert.Equal(4, summary.TotalActions);
        Assert.Equal(3, summary.OpenActions);
    }

    [Fact]
    public async Task Summary_WithNothing_IsZeroNotAnError()
    {
        var summary = (await Service().GetSummaryAsync(AsUser(Me, viewAll: true), default)).Value!;
        Assert.Equal(new DashboardSummaryDto(0, 0, 0, 0, 0), summary);
    }

    [Fact]
    public async Task Summary_PercentageRoundsHalfUp_LikeThePageDid()
    {
        // 1 active of 8 = 12.5 % -> 13 (JavaScript's Math.Round; not banker's rounding)
        AddProject("a", Me);
        for (var i = 0; i < 7; i++) AddProject("p" + i, Me, approved: false);

        var summary = (await Service().GetSummaryAsync(AsUser(Me, viewAll: true), default)).Value!;

        Assert.Equal(13, summary.ActiveProjectsPercent);
    }

    [Fact]
    public async Task Charts_GiveTheChartsOwnCategories_WithTheSameNumbersAsBefore()
    {
        AddProject("running", Me);                                                    // in progress (active)
        AddProject("paused", Me, status: ProjectStatus.OnHold);                       // in progress (active) AND on hold
        AddProject("unapproved pause", Me, approved: false, status: ProjectStatus.OnHold); // on hold only
        AddProject("draft", Me, approved: false);                                     // planning
        AddProject("done", Me, status: ProjectStatus.Completed);                      // completed

        var charts = (await Service().GetChartsAsync(AsUser(Me, viewAll: true), default)).Value!;

        Assert.Equal(
            [("InProgress", 2), ("Planning", 1), ("Completed", 1), ("OnHold", 2)],
            charts.ProjectsByStatus.Select(slice => (slice.Status, slice.Count)).ToArray());
    }

    [Fact]
    public async Task Overview_IsTheCardsAndTheChartTogether_ForEveryoneTheSameAsAskingSeparately()
    {
        AddProject("running", Me);
        AddProject("paused", Me, status: ProjectStatus.OnHold);
        AddProject("draft", Me, approved: false);
        AddProject("done", Someone, status: ProjectStatus.Completed);
        AddProject("hidden from me", Someone);
        AddAction("open", Me, status: ActionStatus.Open);
        AddAction("finished", Me, status: ActionStatus.Completed);
        AddAction("not mine", Someone, status: ActionStatus.Open);
        var service = Service();

        foreach (var query in new[] { AsUser(Me, viewAll: true), AsUser(Me), AsUser(Guid.NewGuid()) })
        {
            var overview = (await service.GetOverviewAsync(query, default)).Value!;
            var summary = (await service.GetSummaryAsync(query, default)).Value!;
            var charts = (await service.GetChartsAsync(query, default)).Value!;

            Assert.Equal(summary, overview.Summary);
            Assert.Equal(charts.ProjectsByStatus.Select(s => (s.Status, s.Count)), overview.Charts.ProjectsByStatus.Select(s => (s.Status, s.Count)));
        }
    }

    // ----------------------------------------------------------------- who sees what

    [Fact]
    public async Task ALimitedUser_IsCountedOnlyOnWhatTheyMaySee_AndOtherTenantsNever()
    {
        AddProject("mine as manager", Me);
        AddProject("mine as owner", Someone, owner: Me);
        AddProject("granted by id", Someone);                                          // via the grant below
        AddProject("granted by unit", Someone, unit: Unit);
        AddProject("hidden", Someone);
        AddProject("other tenant", Me, tenant: OtherTenant);
        var granted = _projectDb.Projects.Single(p => p.Name == "granted by id").Id;
        AddAction("my action", Me, Me, unit: Guid.NewGuid());
        AddAction("granted unit action", Someone, Someone, unit: Unit);                  // via the unit grant
        AddAction("hidden action", Someone, Someone, unit: Guid.NewGuid());
        AddAction("other tenant action", Me, Me, tenant: OtherTenant);

        var service = Service(Granted(projects: [granted], units: [Unit]));
        var summary = (await service.GetSummaryAsync(AsUser(Me), default)).Value!;

        Assert.Equal(4, summary.TotalProjects);   // not "hidden", not the other tenant's
        Assert.Equal(2, summary.TotalActions);    // "my action" and the one in the granted unit
    }

    [Fact]
    public async Task SwitchedOffVisibilityRules_HideWhatTheyCovered()
    {
        AddProject("i manage it", Me);
        AddProject("i own it", Someone, owner: Me);

        var summary = (await Service(Granted(), new VisibilityRules(ViewByOwner: false)).GetSummaryAsync(AsUser(Me), default)).Value!;

        Assert.Equal(1, summary.TotalProjects);
    }

    [Fact]
    public async Task AnActionsApprover_SeesItOnlyWhenVisibilityRulesAreInstalled()
    {
        AddAction("to approve", Someone, Someone, unit: Guid.NewGuid(), approvers: [Me]);

        var without = (await Service(Granted()).GetSummaryAsync(AsUser(Me), default)).Value!;
        var with = (await Service(Granted(), new VisibilityRules()).GetSummaryAsync(AsUser(Me), default)).Value!;

        Assert.Equal(0, without.TotalActions);
        Assert.Equal(1, with.TotalActions);
    }

    // ----------------------------------------------------------------- the day panel

    [Fact]
    public async Task Agenda_HoldsWhatRunsOnTheDay_FromTheDatabase_BothEndsInclusive()
    {
        AddProject("starts today", Me, start: Day, end: Day.AddDays(10));
        AddProject("ends today", Me, start: Day.AddDays(-10), end: Day);
        AddProject("spans the day", Me, start: Day.AddDays(-30), end: Day.AddDays(30), type: ProjectType.Agile);
        AddProject("open end", Me, start: Day.AddDays(-5));
        AddProject("open start", Me, end: Day.AddDays(5));
        AddProject("no dates", Me);                                                   // belongs to no day
        AddProject("ended yesterday", Me, start: Day.AddDays(-9), end: Day.AddDays(-1));
        AddProject("starts tomorrow", Me, start: Day.AddDays(1), end: Day.AddDays(9));
        AddAction("action today", Me, start: Day, end: Day);
        AddAction("action yesterday", Me, start: Day.AddDays(-3), end: Day.AddDays(-1));
        AddAction("action no dates", Me);

        var agenda = (await Service().GetDailyAgendaAsync(AsUser(Me), Day, default)).Value!;

        Assert.Equal(Day, agenda.Date);
        Assert.Equal(
            ["ends today", "open end", "open start", "spans the day", "starts today"],
            agenda.Projects.Select(p => p.Name).Order().ToArray());
        Assert.Equal(agenda.Projects.Count, agenda.ProjectCount);
        Assert.Equal(["action today"], agenda.Actions.Select(a => a.Title).ToArray());
        Assert.Equal(1, agenda.ActionCount);
    }

    [Fact]
    public async Task Agenda_OnADayWithNothing_IsEmpty()
    {
        AddProject("elsewhere", Me, start: Day.AddDays(40), end: Day.AddDays(50));

        var agenda = (await Service().GetDailyAgendaAsync(AsUser(Me), Day, default)).Value!;

        Assert.Empty(agenda.Projects);
        Assert.Empty(agenda.Actions);
        Assert.Equal(0, agenda.ProjectCount + agenda.ActionCount);
    }

    [Fact]
    public async Task Agenda_RowsCarryOnlyWhatThePanelShows_AndRespectVisibility()
    {
        AddProject("visible", Me, start: Day, end: Day);
        AddProject("hidden", Someone, start: Day, end: Day);
        AddProject("other tenant", Me, start: Day, end: Day, tenant: OtherTenant);

        var agenda = (await Service().GetDailyAgendaAsync(AsUser(Me), Day, default)).Value!;

        var row = Assert.Single(agenda.Projects);
        Assert.Equal("visible", row.Name);
        Assert.Equal(ProjectStatus.Active, row.Status);
        Assert.Equal(Day, row.StartDate);
        Assert.Equal(Day, row.EndDate);
    }

    // ----------------------------------------------------------------- a project left "pending" after its approval was decided

    [Fact]
    public async Task APendingProjectWhoseApprovalWasDecided_IsPutRight_InTheCardsAndThePanel()
    {
        var stuck = AddProject("stuck", Me, start: Day, end: Day, approved: false, status: ProjectStatus.Draft);
        stuck.MarkPendingApproval();
        _projectDb.SaveChanges();
        var tracker = new Tracker(new() { [stuck.Id] = ApprovalRunState.Approved });
        var projectService = new ProjectService(new ProjectRepository(_projectDb), _projectDb, new NoRequests(), approvalTracker: tracker);
        var service = Service(projectService: projectService);

        var agenda = (await service.GetDailyAgendaAsync(AsUser(Me), Day, default)).Value!;
        Assert.Equal(ProjectStatus.Active, Assert.Single(agenda.Projects).Status);

        var again = AddProject("stuck too", Me, approved: false);
        again.MarkPendingApproval();
        _projectDb.SaveChanges();
        tracker = new Tracker(new() { [stuck.Id] = ApprovalRunState.Approved, [again.Id] = ApprovalRunState.Approved });
        service = Service(projectService: new ProjectService(new ProjectRepository(_projectDb), _projectDb, new NoRequests(), approvalTracker: tracker));

        var summary = (await service.GetSummaryAsync(AsUser(Me), default)).Value!;
        Assert.Equal(2, summary.TotalProjects);
        Assert.Equal(2, summary.ActiveProjects); // both are approved now, as their approvals say
    }

    // ----------------------------------------------------------------- a day with more items than the panel takes

    private sealed class CutProjects(int total) : IProjectRepository
    {
        public int AskedFor { get; private set; }
        public Task<Project?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult<Project?>(null);
        public Task<NexusCore.SharedKernel.Results.PagedResult<Project>> ListAsync(Nexus.ProjectManagement.Core.Application.Dtos.ListProjectsRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> CodeExistsAsync(Guid tenantId, string code, Guid? excludeId, CancellationToken ct) => Task.FromResult(false);
        public Task AddAsync(Project project, CancellationToken ct) => Task.CompletedTask;
        public Task<ProjectsOnDay> ListRunningOnAsync(ProjectVisibilityScope scope, DateOnly day, int take, CancellationToken ct)
        {
            AskedFor = take;
            var items = Enumerable.Range(0, take).Select(i => new ProjectOnDay(Guid.NewGuid(), "p" + i, ProjectStatus.Active, ApprovalStatus.Approved, day, day, DateTimeOffset.UtcNow)).ToList();
            return Task.FromResult(new ProjectsOnDay(items, total));
        }
    }

    [Fact]
    public async Task Agenda_OnADayWithMoreThanThePanelTakes_ShowsTheNewestButCountsAll()
    {
        var projects = new CutProjects(total: 10_000);
        var service = new PortfolioDashboardService(projects, new ActionItemRepository(_actionDb));

        var agenda = (await service.GetDailyAgendaAsync(AsUser(Me, viewAll: true), Day, default)).Value!;

        Assert.Equal(PortfolioDashboardService.DailyAgendaLimit, projects.AskedFor);
        Assert.Equal(PortfolioDashboardService.DailyAgendaLimit, agenda.Projects.Count);
        Assert.Equal(10_000, agenda.ProjectCount); // the true number, not the number of rows sent
    }
}
