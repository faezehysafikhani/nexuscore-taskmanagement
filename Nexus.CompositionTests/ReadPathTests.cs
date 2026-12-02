using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nexus.Actions.Application;
using Nexus.Actions.Domain;
using Nexus.Actions.Infrastructure;
using Nexus.ProjectManagement.Agile.Domain;
using Nexus.ProjectManagement.Agile.Infrastructure;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Domain;
using Nexus.ProjectManagement.Core.Infrastructure;
using Nexus.ProjectManagement.Waterfall.Domain;
using Nexus.ProjectManagement.Waterfall.Infrastructure;
using NexusCore.Application.Identity.Sessions;

namespace Nexus.CompositionTests;

/// <summary>
/// The reads behind the menu numbers and the portfolio page, by the real repositories on a real (SQLite) database: what the
/// visibility scope lets through, what is counted, that only the needed columns are read and that nothing is left in the change
/// tracker (a read that tracks thousands of entities costs memory and time for nothing). Plus the small rules of the per-request
/// session check.
/// </summary>
public sealed class ReadPathTests : IDisposable
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid OtherTenant = Guid.NewGuid();
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly Guid Someone = Guid.NewGuid();
    private static readonly Guid Unit = Guid.NewGuid();
    private static readonly Guid Calendar = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 2);

    private readonly SqliteConnection _projectConnection = new("Data Source=:memory:");
    private readonly SqliteConnection _actionConnection = new("Data Source=:memory:");
    private readonly ProjectManagementCoreDbContext _projectDb;
    private readonly ActionsDbContext _actionDb;

    public ReadPathTests()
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

    private static ProjectVisibilityScope ProjectScope(Guid user, bool all = false, Guid[]? units = null) =>
        new(Tenant, user, all, true, true, [], units ?? []);

    private static ActionVisibilityScope ActionScope(Guid user, bool all = false) =>
        new(Tenant, user, all, true, true, false, [], [], []);

    private Project AddProject(string name, Guid? manager = null, DateOnly? end = null, bool approved = true, ProjectStatus? status = null,
        Guid? tenant = null, bool archived = false, Guid? unit = null)
    {
        var project = new Project(Guid.NewGuid(), tenant ?? Tenant, name, "C" + Guid.NewGuid().ToString("N")[..8], ProjectType.Waterfall, manager, manager);
        project.UpdateDetails(name, project.Code, manager, manager, unit, null, null, end, null, "a long goal text", null, null, null, "a long charter", null);
        if (approved) project.Approve();
        if (status is { } s) project.ChangeStatus(s);
        if (archived) project.Archive();
        _projectDb.Projects.Add(project);
        _projectDb.SaveChanges();
        return project;
    }

    private ActionItem AddAction(string title, Guid? responsible, ActionStatus? status = null, DateOnly? end = null, Guid? tenant = null)
    {
        var action = new ActionItem(Guid.NewGuid(), tenant ?? Tenant, title, Unit, Calendar, null);
        action.UpdateDetails(title, null, responsible, responsible, Unit, Calendar, null, null, end);
        if (status is { } s) action.ChangeStatus(s);
        _actionDb.Actions.Add(action);
        _actionDb.SaveChanges();
        return action;
    }

    // ----------------------------------------------------------------- projects

    [Fact]
    public async Task ProjectOverview_ListsOnlyWhatTheScopeSees_AndTracksNothing()
    {
        var older = AddProject("older", Me);
        var newer = AddProject("newer", Me);
        AddProject("someone else's", Someone);
        AddProject("other tenant", Me, tenant: OtherTenant);
        AddProject("archived", Me, archived: true);
        var viaUnit = AddProject("in my unit", Someone, unit: Unit);
        _projectDb.ChangeTracker.Clear();

        var rows = await new ProjectRepository(_projectDb).ListOverviewAsync(ProjectScope(Me, units: [Unit]), default);

        // (The order - newest first by CreatedAtUtc - is set by the auditing interceptor, which this bare context does not have.)
        Assert.Equal(new[] { viaUnit.Id, newer.Id, older.Id }.Order(), rows.Select(r => r.Id).Order());
        Assert.Empty(_projectDb.ChangeTracker.Entries());
    }

    [Fact]
    public async Task ProjectOverview_ForAViewAllUser_IsEveryProjectOfTheTenant_ExceptArchivedOnes()
    {
        AddProject("a", Me);
        AddProject("b", Someone);
        AddProject("other tenant", Me, tenant: OtherTenant);
        AddProject("archived", Me, archived: true);

        var rows = await new ProjectRepository(_projectDb).ListOverviewAsync(ProjectScope(Me, all: true), default);

        Assert.Equal(new[] { "a", "b" }, rows.Select(r => r.Name).Order());
    }

    [Fact]
    public async Task OverdueCount_IsApprovedProjectsPastTheirEnd_NotCompletedDraftArchivedOrHidden_AndTracksNothing()
    {
        AddProject("late", Me, end: Today.AddDays(-1));
        AddProject("late too", Me, end: Today.AddDays(-30), status: ProjectStatus.OnHold);
        AddProject("ends today", Me, end: Today);                                              // not past its end yet
        AddProject("no end", Me);
        AddProject("done", Me, end: Today.AddDays(-5), status: ProjectStatus.Completed);
        AddProject("draft", Me, end: Today.AddDays(-5), approved: false);
        AddProject("archived", Me, end: Today.AddDays(-5), archived: true);
        AddProject("not mine", Someone, end: Today.AddDays(-5));
        AddProject("other tenant", Me, end: Today.AddDays(-5), tenant: OtherTenant);
        _projectDb.ChangeTracker.Clear();

        var repository = new ProjectRepository(_projectDb);
        Assert.Equal(2, await repository.CountOverdueAsync(ProjectScope(Me), Today, default));
        Assert.Equal(3, await repository.CountOverdueAsync(ProjectScope(Me, all: true), Today, default));
        Assert.Empty(_projectDb.ChangeTracker.Entries());
    }

    [Fact]
    public async Task ApprovedProjects_AreFoundInOneQuery_OnlyInTheOrganization_AndTrackNothing()
    {
        var approved = AddProject("approved", Me);
        var draft = AddProject("draft", Me, approved: false);
        var foreign = AddProject("other tenant", Me, tenant: OtherTenant);
        _projectDb.ChangeTracker.Clear();

        var found = await new ProjectRepository(_projectDb).ListApprovedIdsAsync(Tenant, [approved.Id, draft.Id, foreign.Id, Guid.NewGuid()], default);

        Assert.Equal([approved.Id], found);
        Assert.Empty(_projectDb.ChangeTracker.Entries());
    }

    [Fact]
    public async Task DueActivities_AreTheUsersLeavesWithNoProgressOrPastTheirEnd_AndOnlyIdsComeBack()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var db = new WaterfallDbContext(new DbContextOptionsBuilder<WaterfallDbContext>().UseSqlite(connection).Options);
        db.Database.EnsureCreated();
        var projectId = Guid.NewGuid();
        Activity Add(string name, Guid? responsible, decimal progress, DateOnly end, Guid? parent = null, Guid? tenant = null)
        {
            var activity = new Activity(Guid.NewGuid(), tenant ?? Tenant, projectId, name, parent);
            activity.UpdateDetails(name, null, parent, null, responsible, null, end.AddDays(-10), end, 10, null, 0);
            activity.UpdateProgress(0, progress);
            db.Activities.Add(activity);
            return activity;
        }

        var fresh = Add("no progress yet", Me, 0, Today.AddDays(20));
        var late = Add("late", Me, 40, Today.AddDays(-1));
        Add("on track", Me, 40, Today.AddDays(5));
        Add("late but finished", Me, 100, Today.AddDays(-9));
        Add("someone else's", Someone, 0, Today.AddDays(5));
        Add("other tenant", Me, 0, Today.AddDays(5), tenant: OtherTenant);
        var group = Add("a group", Me, 0, Today.AddDays(5));
        Add("its child", Me, 40, Today.AddDays(5), parent: group.Id);   // the group has a child, so only the child counts (and it is on track)
        db.SaveChanges();
        db.ChangeTracker.Clear();

        var due = await new ActivityRepository(db).ListDueLeavesAsync(Tenant, Me, Today, default);

        Assert.Equal(new[] { fresh.Id, late.Id }.Order(), due.Select(d => d.Id).Order());
        Assert.All(due, d => Assert.Equal(projectId, d.ProjectId));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task DueTasks_AreTheUsersToDoOrOverdueOnes_AndOnlyIdsComeBack()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var db = new AgileDbContext(new DbContextOptionsBuilder<AgileDbContext>().UseSqlite(connection).Options);
        db.Database.EnsureCreated();
        var projectId = Guid.NewGuid();
        AgileTask Add(Guid? responsible, AgileTaskStatus status, DateOnly? due, Guid? tenant = null)
        {
            var task = new AgileTask(Guid.NewGuid(), tenant ?? Tenant, projectId, "T");
            task.UpdateDetails("T", null, responsible, null, due, AgileTaskPriority.Medium, null);
            task.ChangeStatus(status);
            db.AgileTasks.Add(task);
            return task;
        }

        var toDo = Add(Me, AgileTaskStatus.ToDo, Today.AddDays(9));
        var late = Add(Me, AgileTaskStatus.InProgress, Today.AddDays(-1));
        Add(Me, AgileTaskStatus.InProgress, Today.AddDays(3));
        Add(Me, AgileTaskStatus.Done, Today.AddDays(-4));
        Add(Someone, AgileTaskStatus.ToDo, Today);
        Add(Me, AgileTaskStatus.ToDo, Today, tenant: OtherTenant);
        db.SaveChanges();
        db.ChangeTracker.Clear();

        var due = await new AgileTaskRepository(db).ListDueAsync(Tenant, Me, Today, default);

        Assert.Equal(new[] { toDo.Id, late.Id }.Order(), due.Select(d => d.Id).Order());
        Assert.Empty(db.ChangeTracker.Entries());
    }

    // ----------------------------------------------------------------- actions

    [Fact]
    public async Task ActionOverview_ListsOnlyWhatTheScopeSees_AndTracksNothing()
    {
        var mine = AddAction("mine", Me);
        AddAction("someone else's", Someone);
        AddAction("other tenant", Me, tenant: OtherTenant);
        _actionDb.ChangeTracker.Clear();

        var rows = await new ActionItemRepository(_actionDb).ListOverviewAsync(ActionScope(Me), default);

        var row = Assert.Single(rows);
        Assert.Equal(mine.Id, row.Id);
        Assert.Equal(Unit, row.OrganizationUnitId);
        Assert.Empty(_actionDb.ChangeTracker.Entries());
        Assert.Equal(2, (await new ActionItemRepository(_actionDb).ListOverviewAsync(ActionScope(Me, all: true), default)).Count);
    }

    [Fact]
    public async Task DueActions_AreTheUsersOwnOpenOrOverdueOnes_NotCompleted_NotAnotherUsersOrTenants_AndTrackNothing()
    {
        var open = AddAction("new", Me, ActionStatus.Open);
        var overdue = AddAction("overdue", Me, ActionStatus.InProgress, end: Today.AddDays(-2));
        AddAction("in progress, not late", Me, ActionStatus.InProgress, end: Today.AddDays(3));
        AddAction("late but completed", Me, ActionStatus.Completed, end: Today.AddDays(-2));
        AddAction("someone else's", Someone, ActionStatus.Open);
        AddAction("other tenant", Me, ActionStatus.Open, tenant: OtherTenant);
        _actionDb.ChangeTracker.Clear();

        var ids = await new ActionItemRepository(_actionDb).ListDueIdsForResponsibleAsync(Tenant, Me, Today, default);

        Assert.Equal(new[] { open.Id, overdue.Id }.Order(), ids.Order());
        Assert.Empty(_actionDb.ChangeTracker.Entries());
    }

    // ----------------------------------------------------------------- the per-request session check

    private static SessionValidation Session(DateTimeOffset lastActivity, DateTimeOffset? lastSeen) =>
        new(true, null, null, lastActivity.AddDays(1), 3600, lastActivity, lastSeen);

    [Fact]
    public void ASessionTouchedRecently_NeedsNoWrite_AndOneNotTouchedFor30Seconds_Does()
    {
        var now = DateTimeOffset.UtcNow;
        var threshold = now - TimeSpan.FromSeconds(30);

        Assert.False(Session(now.AddSeconds(-5), now.AddSeconds(-5)).TouchIsDue(activity: false, threshold));
        Assert.False(Session(now.AddSeconds(-5), now.AddSeconds(-5)).TouchIsDue(activity: true, threshold));
        Assert.True(Session(now.AddMinutes(-2), now.AddMinutes(-2)).TouchIsDue(activity: false, threshold));
        Assert.True(Session(now.AddMinutes(-2), now.AddMinutes(-2)).TouchIsDue(activity: true, threshold));
        // Polling keeps "last seen" fresh without moving the idle clock; a real action then still moves the idle clock.
        Assert.False(Session(now.AddMinutes(-2), now.AddSeconds(-1)).TouchIsDue(activity: false, threshold));
        Assert.True(Session(now.AddMinutes(-2), now.AddSeconds(-1)).TouchIsDue(activity: true, threshold));
        // Last seen unknown: leave the decision to the repository's own conditional UPDATE.
        Assert.True(Session(now, null).TouchIsDue(activity: false, threshold));
    }

    [Fact]
    public void TheRequestSnapshot_AnswersOnlyForTheSameUserAndSession_NeverForAnother()
    {
        var snapshot = new RequestSessionSnapshot();
        var user = Guid.NewGuid();
        var session = Guid.NewGuid();
        var state = Session(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        Assert.Null(snapshot.For(user, session));
        Assert.Null(snapshot.PermissionsFor(user));

        snapshot.Set(user, session, state);
        snapshot.SetPermissions(user, ["tasks.view"]);

        Assert.Same(state, snapshot.For(user, session));
        Assert.Null(snapshot.For(Guid.NewGuid(), session));
        Assert.Null(snapshot.For(user, Guid.NewGuid()));
        Assert.Equal(["tasks.view"], snapshot.PermissionsFor(user));
        Assert.Null(snapshot.PermissionsFor(Guid.NewGuid()));
    }
}
