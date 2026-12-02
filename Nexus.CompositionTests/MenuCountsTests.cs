using Nexus.Actions.Application;
using Nexus.Actions.Domain;
using Nexus.Integrations.ProjectVisibility.Application;
using Nexus.Portfolio.Application;
using Nexus.Portfolio.Application.Dtos;
using Nexus.ProjectManagement.Agile.Application;
using Nexus.ProjectManagement.Agile.Domain;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Application.Dtos;
using Nexus.ProjectManagement.Core.Domain;
using Nexus.ProjectManagement.Waterfall.Application;
using Nexus.ProjectManagement.Waterfall.Domain;
using NexusCore.Application.Approvals;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

/// <summary>The menu numbers (task centre, portfolio) and the one-call portfolio page, each answered by the backend on its own.</summary>
public sealed class MenuCountsTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly Guid Someone = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 11, 30);

    // ----------------------------------------------------------------- fakes

    private sealed class FakeProjects(params Project[] projects) : IProjectRepository
    {
        public Task<Project?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(projects.SingleOrDefault(p => p.Id == id));
        public Task<PagedResult<Project>> ListAsync(ListProjectsRequest request, CancellationToken ct) =>
            Task.FromResult(new PagedResult<Project>(projects, request.PageNumber, request.PageSize, projects.Length));
        public Task<bool> CodeExistsAsync(Guid tenantId, string code, Guid? excludeId, CancellationToken ct) => Task.FromResult(false);
        public Task AddAsync(Project project, CancellationToken ct) => Task.CompletedTask;

        // The database filter of the real repository, written out over the list (the real one is tested against a database in DashboardQueryTests).
        private IEnumerable<Project> Visible(ProjectVisibilityScope scope) => projects
            .Where(p => p.TenantId == scope.TenantId && p.Status != ProjectStatus.Archived)
            .Where(p => scope.All || (scope.ByOwner && p.OwnerUserId == scope.UserId) || (scope.ByManager && p.ManagerUserId == scope.UserId)
                || scope.ProjectIds.Contains(p.Id) || (p.OrganizationUnitId is { } unit && scope.OrganizationUnitIds.Contains(unit)));

        public Task<IReadOnlyList<ProjectOverviewRow>> ListOverviewAsync(ProjectVisibilityScope scope, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ProjectOverviewRow>>(Visible(scope).OrderByDescending(p => p.CreatedAtUtc)
                .Select(p => new ProjectOverviewRow(p.Id, p.Name, p.Code, p.Type, p.Status, p.ApprovalStatus, p.StartDate, p.EndDate,
                    p.OrganizationUnitId, p.ManagerUserId, p.OwnerUserId, p.CreatedAtUtc)).ToList());

        public Task<int> CountOverdueAsync(ProjectVisibilityScope scope, DateOnly today, CancellationToken ct) =>
            Task.FromResult(Visible(scope).Count(p => p.ApprovalStatus == ApprovalStatus.Approved
                && p.Status != ProjectStatus.Completed && p.Status != ProjectStatus.Archived && p.EndDate < today));

        public Task<IReadOnlyList<Guid>> ListPendingIdsAsync(ProjectVisibilityScope scope, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Guid>>(Visible(scope).Where(p => p.ApprovalStatus == ApprovalStatus.PendingApproval).Select(p => p.Id).ToList());
    }

    private sealed class FakeActivities(params Activity[] activities) : IActivityRepository
    {
        public Task<Activity?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(activities.SingleOrDefault(a => a.Id == id));
        public Task<IReadOnlyList<Activity>> ListByProjectAsync(Guid projectId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Activity>>(activities.Where(a => a.ProjectId == projectId).ToList());
        public Task<IReadOnlyList<Activity>> ListAssignedLeavesAsync(Guid tenantId, Guid userId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Activity>>(activities
                .Where(a => a.TenantId == tenantId && a.ResponsibleUserId == userId && !activities.Any(c => c.ParentActivityId == a.Id))
                .ToList());
        public Task AddAsync(Activity activity, CancellationToken ct) => Task.CompletedTask;
        public Task RemoveAsync(Activity activity, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeProgressReports(params ActivityProgressSubmission[] reports) : IActivityProgressSubmissionRepository
    {
        public Task<ActivityProgressSubmission?> GetByIdAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<ActivityProgressSubmission>> ListByProjectsAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ActivityProgressSubmission>>(reports.Where(r => projectIds.Contains(r.ProjectId)).ToList());
        public Task<IReadOnlyList<ActivityProgressSubmission>> ListByActivityAsync(Guid activityId, CancellationToken ct) => throw new NotSupportedException();
        public Task AddAsync(ActivityProgressSubmission submission, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeTasks(params AgileTask[] tasks) : IAgileTaskRepository
    {
        public Task<AgileTask?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(tasks.SingleOrDefault(t => t.Id == id));
        public Task<IReadOnlyList<AgileTask>> ListByProjectAsync(Guid projectId, int? sprintNumber, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<AgileTask>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<AgileTask>> ListAssignedAsync(Guid tenantId, Guid userId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AgileTask>>(tasks.Where(t => t.TenantId == tenantId && t.ResponsibleUserId == userId).ToList());
        public Task AddAsync(AgileTask task, CancellationToken ct) => Task.CompletedTask;
        public Task RemoveAsync(AgileTask task, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeTaskRequests(params AgileTaskStatusSubmission[] requests) : IAgileTaskStatusSubmissionRepository
    {
        public Task<AgileTaskStatusSubmission?> GetByIdAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<AgileTaskStatusSubmission>> ListByProjectsAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AgileTaskStatusSubmission>>(requests.Where(r => projectIds.Contains(r.ProjectId)).ToList());
        public Task<IReadOnlyList<AgileTaskStatusSubmission>> ListByTaskAsync(Guid taskId, CancellationToken ct) => throw new NotSupportedException();
        public Task AddAsync(AgileTaskStatusSubmission submission, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeActions(params ActionItem[] actions) : IActionItemRepository
    {
        public Task<ActionItem?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(actions.SingleOrDefault(a => a.Id == id));
        public Task<IReadOnlyList<ActionItem>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken ct) => Task.FromResult<IReadOnlyList<ActionItem>>(actions);
        public Task AddAsync(ActionItem action, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<ActionOverviewRow>> ListOverviewAsync(ActionVisibilityScope scope, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ActionOverviewRow>>(actions
                .Where(a => a.TenantId == scope.TenantId)
                .Where(a => scope.All || (scope.ByOwner && a.OwnerUserId == scope.UserId) || (scope.ByResponsible && a.ResponsibleUserId == scope.UserId)
                    || (scope.ByApprovers && a.ApproverUserIds.Contains(scope.UserId)) || scope.ActionIds.Contains(a.Id)
                    || scope.OrganizationUnitIds.Contains(a.OrganizationUnitId) || (a.ProjectId is { } project && scope.ProjectIds.Contains(project)))
                .OrderByDescending(a => a.CreatedAtUtc)
                .Select(a => new ActionOverviewRow(a.Id, a.Title, a.Status, a.StartDate, a.EndDate, a.OrganizationUnitId, a.ResponsibleUserId, a.CreatedAtUtc)).ToList());
    }

    private sealed class FakeActionRequests(params ActionStatusSubmission[] requests) : IActionStatusSubmissionRepository
    {
        public Task<ActionStatusSubmission?> GetByIdAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<ActionStatusSubmission>> ListByActionsAsync(IReadOnlyCollection<Guid> actionIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ActionStatusSubmission>>(requests.Where(r => actionIds.Contains(r.ActionId)).ToList());
        public Task<IReadOnlyList<ActionStatusSubmission>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken ct) => throw new NotSupportedException();
        public Task AddAsync(ActionStatusSubmission submission, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Saves : IProjectManagementUnitOfWork
    {
        public int Count { get; private set; }
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) { Count++; return Task.FromResult(1); }
    }

    private sealed class NoRequests : IApprovalRequester
    {
        public Task<ApprovalRequestOutcome> RequestApprovalAsync(ApprovalSubject subject, CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>What Workflow says about each project's newest approval.</summary>
    private sealed class Tracker(Dictionary<Guid, ApprovalRunState?> latest) : IApprovalTracker
    {
        public int Lookups { get; private set; }
        public Task<ApprovalRunSnapshot?> GetLatestAsync(ApprovalSubject subject, CancellationToken ct)
        {
            Lookups++;
            return Task.FromResult(latest.TryGetValue(subject.SubjectId, out var state) && state is { } s ? new ApprovalRunSnapshot(s, null, null) : null);
        }
        public Task<int> WithdrawAsync(ApprovalSubject subject, CancellationToken ct) => Task.FromResult(0);
    }

    private sealed class FixedMembership(params Guid[] projectIds) : IProjectMembershipReader
    {
        public Task<IReadOnlySet<Guid>> ListProjectIdsForUserAsync(Guid tenantId, Guid userId, CancellationToken ct) =>
            Task.FromResult<IReadOnlySet<Guid>>(projectIds.ToHashSet());
    }

    // ----------------------------------------------------------------- builders

    private static Project NewProject(ProjectType type, bool approved, Guid? manager = null, DateOnly? end = null, ProjectStatus? status = null)
    {
        var project = new Project(Guid.NewGuid(), Tenant, "P " + Guid.NewGuid().ToString("N")[..6], "C" + Guid.NewGuid().ToString("N")[..6], type, manager);
        project.UpdateDetails(project.Name, project.Code, manager, null, null, null, Today.AddDays(-60), end ?? Today.AddDays(30),
            null, null, null, null, null, null, null);
        if (approved) project.Approve();
        if (status is { } s) project.ChangeStatus(s);
        return project;
    }

    private static Activity NewActivity(Project project, Guid? responsible, decimal progress, DateOnly end, Guid? parent = null)
    {
        var activity = new Activity(Guid.NewGuid(), Tenant, project.Id, "A", parent);
        activity.UpdateDetails("A", null, parent, null, responsible, null, end.AddDays(-10), end, 10, null, 0);
        activity.UpdateProgress(0, progress);
        return activity;
    }

    private static AgileTask NewTask(Project project, Guid? responsible, AgileTaskStatus status, DateOnly? due)
    {
        var task = new AgileTask(Guid.NewGuid(), Tenant, project.Id, "T");
        task.UpdateDetails("T", null, responsible, null, due, AgileTaskPriority.Medium, null);
        task.ChangeStatus(status);
        return task;
    }

    private static ActionItem NewAction(Guid? responsible, ActionStatus status, DateOnly? end, Guid? owner = null)
    {
        var action = new ActionItem(Guid.NewGuid(), Tenant, "Act", Guid.NewGuid(), Guid.NewGuid());
        action.UpdateDetails("Act", null, owner, responsible, action.OrganizationUnitId, action.WorkCalendarId, null, end?.AddDays(-5), end);
        action.ChangeStatus(status);
        return action;
    }

    // ----------------------------------------------------------------- task centre

    [Fact]
    public async Task Waterfall_CountsMyNewOrOverdueLeafActivitiesInApprovedProjects_NotParentsWaitingOrUnapproved()
    {
        var approved = NewProject(ProjectType.Waterfall, approved: true);
        var draft = NewProject(ProjectType.Waterfall, approved: false);

        var fresh = NewActivity(approved, Me, 0, Today.AddDays(10));            // new: counts
        var late = NewActivity(approved, Me, 40, Today.AddDays(-1));            // overdue: counts
        var onTrack = NewActivity(approved, Me, 40, Today.AddDays(5));          // started, not late: no
        var finished = NewActivity(approved, Me, 100, Today.AddDays(-3));       // done: no
        var parent = NewActivity(approved, Me, 0, Today.AddDays(10));           // has a child: no
        var child = NewActivity(approved, Someone, 0, Today.AddDays(10), parent.Id);
        var waiting = NewActivity(approved, Me, 0, Today.AddDays(10));          // report pending: no
        var notApproved = NewActivity(draft, Me, 0, Today.AddDays(10));         // project not approved: no
        var notMine = NewActivity(approved, Someone, 0, Today.AddDays(10));

        var report = new ActivityProgressSubmission(Guid.NewGuid(), Tenant, approved.Id, waiting.Id, 50, null, null);
        report.MarkPendingApproval();

        var source = new WaterfallTaskCenterCountSource(
            new FakeActivities(fresh, late, onTrack, finished, parent, child, waiting, notApproved, notMine),
            new FakeProgressReports(report), new FakeProjects(approved, draft));

        Assert.Equal(2, await source.CountAsync(Tenant, Me, Today, CancellationToken.None));
    }

    [Fact]
    public async Task Agile_CountsMyToDoOrOverdueTasksInApprovedProjects_NotDoneOrWaiting()
    {
        var approved = NewProject(ProjectType.Agile, approved: true);
        var draft = NewProject(ProjectType.Agile, approved: false);

        var todo = NewTask(approved, Me, AgileTaskStatus.ToDo, null);                       // counts
        var late = NewTask(approved, Me, AgileTaskStatus.InProgress, Today.AddDays(-2));    // counts
        var doing = NewTask(approved, Me, AgileTaskStatus.InProgress, Today.AddDays(2));    // no
        var done = NewTask(approved, Me, AgileTaskStatus.Done, Today.AddDays(-2));          // no
        var waiting = NewTask(approved, Me, AgileTaskStatus.ToDo, null);                    // request pending: no
        var unapproved = NewTask(draft, Me, AgileTaskStatus.ToDo, null);                    // no

        var request = new AgileTaskStatusSubmission(Guid.NewGuid(), Tenant, approved.Id, waiting.Id, AgileTaskStatus.ToDo, AgileTaskStatus.InProgress, null);
        request.MarkPendingApproval();

        var source = new AgileTaskCenterCountSource(
            new FakeTasks(todo, late, doing, done, waiting, unapproved), new FakeTaskRequests(request), new FakeProjects(approved, draft));

        Assert.Equal(2, await source.CountAsync(Tenant, Me, Today, CancellationToken.None));
    }

    [Fact]
    public async Task Actions_CountMyOpenOrOverdueActions_NotCompletedWaitingOrOthers()
    {
        var open = NewAction(Me, ActionStatus.Open, Today.AddDays(5));              // counts
        var late = NewAction(Me, ActionStatus.InProgress, Today.AddDays(-1));       // counts
        var running = NewAction(Me, ActionStatus.InProgress, Today.AddDays(3));     // no
        var completed = NewAction(Me, ActionStatus.Completed, Today.AddDays(-9));   // no
        var waiting = NewAction(Me, ActionStatus.Open, Today.AddDays(5));           // request pending: no
        var others = NewAction(Someone, ActionStatus.Open, Today.AddDays(5));       // no

        var request = new ActionStatusSubmission(Guid.NewGuid(), Tenant, null, waiting.Id, ActionStatus.Open, ActionStatus.InProgress, null);
        request.MarkPendingApproval();

        var source = new ActionTaskCenterCountSource(new FakeActions(open, late, running, completed, waiting, others), new FakeActionRequests(request));

        Assert.Equal(2, await source.CountAsync(Tenant, Me, Today, CancellationToken.None));
    }

    // ----------------------------------------------------------------- portfolio

    [Fact]
    public async Task PortfolioCount_IsVisibleApprovedProjectsPastTheirEnd_NotCompletedDraftOrHidden()
    {
        var overdue = NewProject(ProjectType.Waterfall, approved: true, manager: Me, end: Today.AddDays(-1));
        var completed = NewProject(ProjectType.Waterfall, approved: true, manager: Me, end: Today.AddDays(-1), status: ProjectStatus.Completed);
        var notApproved = NewProject(ProjectType.Waterfall, approved: false, manager: Me, end: Today.AddDays(-1));
        var onTime = NewProject(ProjectType.Agile, approved: true, manager: Me, end: Today.AddDays(1));
        var someoneElses = NewProject(ProjectType.Waterfall, approved: true, manager: Someone, end: Today.AddDays(-1));

        var service = new PortfolioService(new FakeProjects(overdue, completed, notApproved, onTime, someoneElses), new FakeActions());
        var result = await service.GetCountsAsync(new PortfolioQuery(Tenant, Me, false, null, null), Today, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value!.OverdueProjects);
    }

    [Fact]
    public async Task PortfolioOverview_GivesTheVisibleProjectsAndActionsWithOnlyThePageFields_AndTeamMembership()
    {
        var managed = NewProject(ProjectType.Waterfall, approved: true, manager: Me);
        var onTeam = NewProject(ProjectType.Agile, approved: false, manager: Someone);
        var archived = NewProject(ProjectType.Waterfall, approved: true, manager: Me, status: ProjectStatus.Archived);
        var hidden = NewProject(ProjectType.Waterfall, approved: true, manager: Someone);
        var myAction = NewAction(Me, ActionStatus.Open, Today);
        var otherAction = NewAction(Someone, ActionStatus.Open, Today, owner: Someone);

        var service = new PortfolioService(
            new FakeProjects(managed, onTeam, archived, hidden), new FakeActions(myAction, otherAction),
            visibilityProviders: [new TeamMembershipVisibilityProvider(null)],
            membershipReader: new FixedMembership(onTeam.Id));

        // The team member sees the project through the membership grant in the real host; here the grant comes from the manager rule
        // for "managed" and the membership only marks "onTeam" as a team project (it is hidden without a grant).
        var result = await service.GetOverviewAsync(new PortfolioQuery(Tenant, Me, false, null, null), CancellationToken.None);

        Assert.True(result.IsSuccess);
        var row = Assert.Single(result.Value!.Projects);
        Assert.Equal(managed.Id, row.Id);
        Assert.False(row.IsTeamMember);
        Assert.Equal(ProjectType.Waterfall, row.Type);
        Assert.Equal(ApprovalStatus.Approved, row.ApprovalStatus);
        var action = Assert.Single(result.Value.Actions);
        Assert.Equal(myAction.Id, action.Id);

        var everything = await service.GetOverviewAsync(new PortfolioQuery(Tenant, Me, true, null, null), CancellationToken.None);
        Assert.Equal(3, everything.Value!.Projects.Count); // archived left out
        Assert.True(everything.Value.Projects.Single(p => p.Id == onTeam.Id).IsTeamMember);
        Assert.Equal(2, everything.Value.Actions.Count);
    }

    // ----------------------------------------------------------------- stale "pending" projects (the base's approval repair)

    private static Project Pending(DateOnly end)
    {
        var project = NewProject(ProjectType.Waterfall, approved: false, manager: Me, end: end);
        project.MarkPendingApproval();
        return project;
    }

    [Fact]
    public async Task PortfolioOverview_PutsRightAProjectLeftPendingAfterItsApprovalWasDecided_WithoutTouchingTheRest()
    {
        var decided = Pending(Today.AddDays(30));     // Workflow approved it, the project still says pending
        var running = Pending(Today.AddDays(30));     // still being decided: stays pending
        var lost = Pending(Today.AddDays(30));        // no approval at all: back to not sent
        var approved = NewProject(ProjectType.Waterfall, approved: true, manager: Me);
        var tracker = new Tracker(new() { [decided.Id] = ApprovalRunState.Approved, [running.Id] = ApprovalRunState.InProgress });
        var projects = new FakeProjects(decided, running, lost, approved);
        var saves = new Saves();
        var service = new PortfolioService(projects, new FakeActions(),
            projectService: new ProjectService(projects, saves, new NoRequests(), approvalTracker: tracker));

        var result = await service.GetOverviewAsync(new PortfolioQuery(Tenant, Me, false, null, null), CancellationToken.None);

        var rows = result.Value!.Projects.ToDictionary(p => p.Id);
        Assert.Equal(ApprovalStatus.Approved, rows[decided.Id].ApprovalStatus);
        Assert.Equal(ProjectStatus.Active, rows[decided.Id].Status);
        Assert.Equal(ApprovalStatus.PendingApproval, rows[running.Id].ApprovalStatus);
        Assert.Equal(ApprovalStatus.NotSubmitted, rows[lost.Id].ApprovalStatus);
        Assert.Equal(ApprovalStatus.Approved, rows[approved.Id].ApprovalStatus);
        Assert.Equal(3, tracker.Lookups); // only the pending ones are looked up
        Assert.Equal(ApprovalStatus.Approved, decided.ApprovalStatus); // and the repair is stored, as on a single read
        Assert.Equal(1, saves.Count); // all the repairs are saved together, not one save per project
    }

    [Fact]
    public async Task PortfolioCount_CountsAnOverdueProjectWhoseApprovalWasDecidedButLeftPending()
    {
        var decidedLate = Pending(Today.AddDays(-1));
        var tracker = new Tracker(new() { [decidedLate.Id] = ApprovalRunState.Approved });
        var projects = new FakeProjects(decidedLate);
        var service = new PortfolioService(projects, new FakeActions(),
            projectService: new ProjectService(projects, new Saves(), new NoRequests(), approvalTracker: tracker));

        var result = await service.GetCountsAsync(new PortfolioQuery(Tenant, Me, false, null, null), Today, CancellationToken.None);

        Assert.Equal(1, result.Value!.OverdueProjects);
    }

    // ----------------------------------------------------------------- the words the portfolio prints

    private sealed class Names(Dictionary<Guid, string> units, Dictionary<Guid, string> people) : IPortfolioNames
    {
        public List<Guid> AskedUnits { get; } = [];
        public List<Guid> AskedPeople { get; } = [];
        public Task<IReadOnlyDictionary<Guid, string>> UnitPathsAsync(Guid tenantId, IReadOnlyCollection<Guid> unitIds, CancellationToken ct)
        {
            AskedUnits.AddRange(unitIds);
            return Task.FromResult<IReadOnlyDictionary<Guid, string>>(units);
        }

        public Task<IReadOnlyDictionary<Guid, string>> PersonLabelsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct)
        {
            AskedPeople.AddRange(userIds);
            return Task.FromResult<IReadOnlyDictionary<Guid, string>>(people);
        }
    }

    [Fact]
    public async Task PortfolioOverview_RowsCarryTheirUnitAndPersonWords_SoThePageNeedsNoUnitTreeOrUserList()
    {
        var unit = Guid.NewGuid();
        var project = NewProject(ProjectType.Waterfall, approved: true, manager: Me);
        project.UpdateDetails(project.Name, project.Code, Me, Me, unit, null, project.StartDate, project.EndDate, null, null, null, null, null, null, null);
        var action = NewAction(Me, ActionStatus.Open, Today);
        var names = new Names(
            new() { [unit] = "پست بانک > فناوری", [action.OrganizationUnitId] = "پست بانک > مالی" },
            new() { [Me] = "0012345679", [Guid.NewGuid()] = "someone not on the page" });
        var service = new PortfolioService(new FakeProjects(project), new FakeActions(action), names: names);

        var overview = (await service.GetOverviewAsync(new PortfolioQuery(Tenant, Me, true, null, null), CancellationToken.None)).Value!;

        var row = Assert.Single(overview.Projects);
        Assert.Equal("پست بانک > فناوری", row.UnitPath);
        Assert.Equal("0012345679", row.ManagerLabel);
        var actionRow = Assert.Single(overview.Actions);
        Assert.Equal("پست بانک > مالی", actionRow.UnitPath);
        Assert.Equal("0012345679", actionRow.ResponsibleLabel);
        Assert.Equal(2, names.AskedUnits.Count);   // only the units that are listed, once each
        Assert.Equal([Me], names.AskedPeople);     // only the people who are listed, once each
    }
}

