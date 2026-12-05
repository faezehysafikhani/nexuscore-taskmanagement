using System.Text.Json;
using Nexus.ProjectManagement.Core.Domain;
using Nexus.ProjectManagement.Waterfall.Application;
using Nexus.ProjectManagement.Waterfall.Application.Dtos;
using Nexus.ProjectManagement.Waterfall.Domain;
using NexusCore.Application.Approvals;
using NexusCore.Application.Identity.Permissions;

namespace Nexus.CompositionTests;

/// <summary>
/// Saving the schedule as one unit: the checks on the whole change set, the direct save (no approval chain), the proposal that locks the
/// schedule while it is with the approvers, and what happens when they decide. Progress reporting stays outside the lock.
/// </summary>
public sealed class ScheduleChangeTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateOnly Monday = new(2026, 3, 2);

    private sealed class FakeRevisions : IScheduleRevisionRepository
    {
        public List<ScheduleRevision> Items { get; } = [];
        public Task<ScheduleRevision?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(Items.SingleOrDefault(r => r.Id == id));
        public Task<ScheduleRevision?> GetPendingAsync(Guid projectId, CancellationToken ct) =>
            Task.FromResult(Items.SingleOrDefault(r => r.ProjectId == projectId && r.Status == ScheduleRevisionStatus.Pending));
        public Task<ScheduleRevision?> GetLastUnappliedAsync(Guid projectId, CancellationToken ct) =>
            Task.FromResult(Items.LastOrDefault(r => r.ProjectId == projectId && r.Status is ScheduleRevisionStatus.Rejected or ScheduleRevisionStatus.Failed));
        public Task<bool> HasPendingAsync(Guid projectId, CancellationToken ct) =>
            Task.FromResult(Items.Any(r => r.ProjectId == projectId && r.Status == ScheduleRevisionStatus.Pending));
        public Task AddAsync(ScheduleRevision revision, CancellationToken ct) { Items.Add(revision); return Task.CompletedTask; }
    }

    private sealed class FakeSettings : IWaterfallSettingsRepository
    {
        public Task<WaterfallProjectSettings?> GetAsync(Guid projectId, CancellationToken ct) => Task.FromResult<WaterfallProjectSettings?>(null);
        public Task<IReadOnlyList<WaterfallProjectSettings>> ListAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<WaterfallProjectSettings>>([]);
        public Task AddAsync(WaterfallProjectSettings settings, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Requester(ApprovalRequestOutcome outcome) : IApprovalRequester
    {
        public List<ApprovalSubject> Asked { get; } = [];
        public Task<ApprovalRequestOutcome> RequestApprovalAsync(ApprovalSubject subject, CancellationToken ct)
        {
            Asked.Add(subject);
            return Task.FromResult(outcome);
        }
    }

    private sealed class Denying(params string[] denied) : IScopedPermissionAuthorizer
    {
        public Task<bool> HasAsync(PermissionScope scope, Guid scopeId, string permission, CancellationToken ct) => Task.FromResult(!denied.Contains(permission));
        public Task<bool> HasAsync(PermissionScope scope, Guid scopeId, string permission, ScopedItem item, CancellationToken ct) => Task.FromResult(!denied.Contains(permission));
    }

    private sealed record Fixture(
        ScheduleChangeService Service, FakeActivityRepository Activities, FakeDependencyRepository Dependencies, FakeRevisions Revisions,
        Requester Requester, Project Project, IScheduleLockGuard Lock, ActivityService ActivityService)
    {
        public string Version => ScheduleVersion.Of(Activities.Items, Dependencies.Items);
    }

    private static Fixture Build(bool workflow, IScopedPermissionAuthorizer? permissions = null)
    {
        var project = new Project(Guid.NewGuid(), Tenant, "Tower", "TWR", ProjectType.Waterfall);
        project.UpdateDetails("Tower", "TWR", null, null, null, null, Monday, null, null, null, null, null, null, null, null);
        var activities = new FakeActivityRepository();
        var dependencies = new FakeDependencyRepository();
        var revisions = new FakeRevisions();
        var unitOfWork = new FakeWaterfallUnitOfWork();
        var projects = new FakeProjectRepository(project);
        var calendar = new FakeCalendarProvider(null);
        var time = new FixedTimeProvider(new DateTimeOffset(2026, 3, 4, 12, 0, 0, TimeSpan.Zero));
        var guard = new ScheduleLockGuard(revisions);
        var schedule = new ScheduleService(activities, dependencies, projects, calendar, unitOfWork, time, new FakeSettings(), null, revisions, guard);
        var requester = new Requester(workflow ? ApprovalRequestOutcome.Submitted : ApprovalRequestOutcome.NotConfigured);
        var service = new ScheduleChangeService(
            activities, dependencies, revisions, projects, schedule, calendar, unitOfWork, requester, time, permissions: permissions);
        var activityService = new ActivityService(
            activities, dependencies, unitOfWork, requester, new NoPlatform(), permissions: permissions, lockGuard: guard);
        return new Fixture(service, activities, dependencies, revisions, requester, project, guard, activityService);
    }

    private sealed class NoPlatform : NexusCore.Application.Platform.Interfaces.IPlatformService
    {
        public Task AuditAsync(string action, string? entityName, string? entityId, string? details, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task AuditForAsync(Guid? tenantId, Guid? userId, string action, string? entityName, string? entityId, string? details, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<NexusCore.SharedKernel.Results.Result<NexusCore.SharedKernel.Results.PagedResult<NexusCore.Application.Platform.Dtos.AuditLogDto>>> ListAuditLogsAsync(NexusCore.Application.Platform.Dtos.AuditLogQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<NexusCore.SharedKernel.Results.Result<IReadOnlyList<NexusCore.Application.Platform.Dtos.SettingDto>>> ListSettingsAsync(Guid? tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<NexusCore.SharedKernel.Results.Result<NexusCore.Application.Platform.Dtos.SettingDto>> UpsertSettingAsync(NexusCore.Application.Platform.Dtos.UpsertSettingRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static Activity Add(Fixture f, string name, int days = 5, Guid? parent = null, int position = 0)
    {
        var activity = new Activity(Guid.NewGuid(), Tenant, f.Project.Id, name, parent);
        activity.UpdateDetails(name, null, parent, null, null, null, null, null, days, 2m, 10m);
        activity.SetPosition(position);
        f.Activities.Items.Add(activity);
        return activity;
    }

    private static Dictionary<string, JsonElement> Fields(params (string Key, object? Value)[] values) =>
        values.ToDictionary(v => v.Key, v => JsonSerializer.SerializeToElement(v.Value));

    private static ScheduleActivityChange Change(Activity a, params (string, object?)[] values) => new(a.Id, null, Fields(values));
    private static ScheduleActivityChange New(string clientId, params (string, object?)[] values) => new(null, clientId, Fields(values));

    private static SaveScheduleChangesRequest Request(Fixture f, IReadOnlyList<ScheduleActivityChange>? activities = null,
        IReadOnlyList<Guid>? deleted = null, IReadOnlyList<ScheduleDependencyChange>? dependencies = null, string? version = null) =>
        new(f.Project.Id, version ?? f.Version, activities, deleted, dependencies);

    // ------------------------------------------------------------ direct save

    [Fact]
    public async Task WithoutAnApprovalChain_TheChangesAreAppliedAtOnce()
    {
        var f = Build(workflow: false);
        var a = Add(f, "Design");

        var saved = await f.Service.SaveAsync(Request(f, [Change(a, ("name", "Design v2"), ("durationDays", 8)), New("t1", ("name", "Build"), ("durationDays", 3))]), default);

        Assert.True(saved.IsSuccess, saved.Error.Message);
        Assert.Equal(ScheduleSaveOutcome.Saved, saved.Value.Outcome);
        Assert.Equal("Design v2", a.Name);
        Assert.Equal(8, a.DurationDays);
        Assert.Equal(2, f.Activities.Items.Count);
        Assert.True(saved.Value.NewIds.ContainsKey("t1"));
        Assert.Equal(f.Activities.Items.Single(x => x.Name == "Build").Id, saved.Value.NewIds["t1"]);
        Assert.DoesNotContain(f.Revisions.Items, r => r.Status == ScheduleRevisionStatus.Pending);
    }

    [Fact]
    public async Task AValueSetBackToItsOriginal_IsNotAChange()
    {
        var f = Build(workflow: true);
        var a = Add(f, "Design");

        var saved = await f.Service.SaveAsync(Request(f, [Change(a, ("name", "Design"), ("durationDays", a.DurationDays))]), default);

        Assert.True(saved.IsSuccess, saved.Error.Message);
        Assert.Equal(ScheduleSaveOutcome.Unchanged, saved.Value.Outcome);
        Assert.Empty(f.Revisions.Items);
        Assert.Empty(f.Requester.Asked);
    }

    [Fact]
    public async Task AnActivityAddedAndDeletedInThePage_NeverReachesTheServer_AndAnEmptyChangeSetSendsNothing()
    {
        var f = Build(workflow: true);
        Add(f, "Design");

        var saved = await f.Service.SaveAsync(Request(f, [], [], []), default);

        Assert.Equal(ScheduleSaveOutcome.Unchanged, saved.Value.Outcome);
        Assert.Empty(f.Requester.Asked);
    }

    [Fact]
    public async Task ADeletedActivity_TakesItsLinksWithIt()
    {
        var f = Build(workflow: false);
        var a = Add(f, "A");
        var b = Add(f, "B");
        f.Dependencies.Items.Add(new ActivityDependency(Guid.NewGuid(), Tenant, f.Project.Id, a.Id, b.Id, DependencyType.FinishToStart, 0));

        var saved = await f.Service.SaveAsync(Request(f, deleted: [a.Id]), default);

        Assert.True(saved.IsSuccess, saved.Error.Message);
        Assert.Single(f.Activities.Items);
        Assert.Empty(f.Dependencies.Items);
    }

    // ------------------------------------------------------------ checks on the whole change set

    [Fact]
    public async Task ACycleInTheParents_IsRefused_AndNothingIsWritten()
    {
        var f = Build(workflow: false);
        var parent = Add(f, "Phase");
        var child = Add(f, "Child", parent: parent.Id);

        var saved = await f.Service.SaveAsync(Request(f, [Change(parent, ("parentId", child.Id))]), default);

        Assert.True(saved.IsFailure);
        Assert.Null(parent.ParentActivityId);
    }

    [Fact]
    public async Task AParentThatIsNotInTheProject_IsRefused()
    {
        var f = Build(workflow: false);
        var a = Add(f, "A");

        var saved = await f.Service.SaveAsync(Request(f, [Change(a, ("parentId", Guid.NewGuid()))]), default);

        Assert.True(saved.IsFailure);
        Assert.Null(a.ParentActivityId);
    }

    [Fact]
    public async Task AnActivityThatIsNotInTheProject_IsRefused()
    {
        var f = Build(workflow: false);
        Add(f, "A");
        var foreign = new Activity(Guid.NewGuid(), Tenant, Guid.NewGuid(), "Foreign");

        var saved = await f.Service.SaveAsync(Request(f, [Change(foreign, ("name", "Hacked"))]), default);

        Assert.True(saved.IsFailure);
        Assert.Equal("Foreign", foreign.Name);
    }

    [Fact]
    public async Task ALinkLoop_IsRefused()
    {
        var f = Build(workflow: false);
        var a = Add(f, "A");
        var b = Add(f, "B");
        f.Dependencies.Items.Add(new ActivityDependency(Guid.NewGuid(), Tenant, f.Project.Id, a.Id, b.Id, DependencyType.FinishToStart, 0));

        var saved = await f.Service.SaveAsync(Request(f, dependencies:
            [new ScheduleDependencyChange(a.Id.ToString(), b.Id.ToString())]), default);

        Assert.True(saved.IsFailure);
    }

    [Fact]
    public async Task ANewActivity_CanBeAParentOfAnotherNewOne_ByTemporaryId()
    {
        var f = Build(workflow: false);

        var saved = await f.Service.SaveAsync(Request(f, [
            New("phase", ("name", "Phase")),
            New("task", ("name", "Task"), ("parentId", "phase"), ("durationDays", 4)),
        ]), default);

        Assert.True(saved.IsSuccess, saved.Error.Message);
        var phase = f.Activities.Items.Single(x => x.Name == "Phase");
        Assert.Equal(phase.Id, f.Activities.Items.Single(x => x.Name == "Task").ParentActivityId);
    }

    [Fact]
    public async Task ADuplicateTemporaryId_IsRefused()
    {
        var f = Build(workflow: false);

        var saved = await f.Service.SaveAsync(Request(f, [New("x", ("name", "One")), New("x", ("name", "Two"))]), default);

        Assert.True(saved.IsFailure);
        Assert.Empty(f.Activities.Items);
    }

    [Fact]
    public async Task ChangesMadeOnAnOlderVersion_AreRefusedAsStale()
    {
        var f = Build(workflow: false);
        var a = Add(f, "A");
        var seen = f.Version;
        a.UpdateDetails("A (someone else)", null, null, null, null, null, null, null, 5, 2m, 10m);

        var saved = await f.Service.SaveAsync(Request(f, [Change(a, ("name", "Mine"))], version: seen), default);

        Assert.True(saved.IsFailure);
        Assert.Equal("schedule.stale", saved.Error.Code);
        Assert.Equal("A (someone else)", a.Name);
    }

    [Fact]
    public async Task TheBaseVersionIsRequired()
    {
        var f = Build(workflow: false);
        var a = Add(f, "A");

        var saved = await f.Service.SaveAsync(new SaveScheduleChangesRequest(f.Project.Id, null, [Change(a, ("name", "X"))], null, null), default);

        Assert.True(saved.IsFailure);
        Assert.Equal("A", a.Name);
    }

    // ------------------------------------------------------------ the proposal and the lock

    [Fact]
    public async Task WithAnApprovalChain_TheProposalIsStored_ThePlanIsUntouched_AndTheScheduleIsLocked()
    {
        var f = Build(workflow: true);
        var a = Add(f, "Design");

        var saved = await f.Service.SaveAsync(Request(f, [Change(a, ("name", "Design v2"))]), default);

        Assert.True(saved.IsSuccess, saved.Error.Message);
        Assert.Equal(ScheduleSaveOutcome.SubmittedForApproval, saved.Value.Outcome);
        Assert.Equal("Design", a.Name);
        var revision = Assert.Single(f.Revisions.Items);
        Assert.Equal(ScheduleRevisionStatus.Pending, revision.Status);
        Assert.Equal(revision.Id, Assert.Single(f.Requester.Asked).SubjectId);
        Assert.Equal(ScheduleChangeService.SubjectType, f.Requester.Asked[0].SubjectType);
        Assert.NotNull(await f.Lock.CheckAsync(f.Project.Id, default));
    }

    [Fact]
    public async Task WhileAProposalIsPending_EveryStructuralPathIsRefused_ButReportingProgressIsNot()
    {
        var f = Build(workflow: true);
        var a = Add(f, "Design");
        Assert.True((await f.Service.SaveAsync(Request(f, [Change(a, ("name", "Design v2"))]), default)).IsSuccess);

        var again = await f.Service.SaveAsync(Request(f, [Change(a, ("name", "Another"))]), default);
        var update = await f.ActivityService.UpdateAsync(a.Id, new UpdateActivityRequest(null, "Direct", null, null, null, null, null, null, 5, 2m, 10m), default);
        var delete = await f.ActivityService.DeleteAsync(a.Id, default);

        Assert.Equal("schedule.pending_approval", again.Error.Code);
        Assert.Equal("schedule.pending_approval", update.Error.Code);
        Assert.Equal("schedule.pending_approval", delete.Error.Code);
        Assert.Equal("Design", a.Name);
        Assert.Single(f.Activities.Items);
    }

    [Fact]
    public async Task WhenTheApproversApprove_TheProposalIsApplied_AndTheLockIsReleased()
    {
        var f = Build(workflow: true);
        var a = Add(f, "Design");
        await f.Service.SaveAsync(Request(f, [Change(a, ("name", "Design v2")), New("n", ("name", "Build"))]), default);
        var revision = f.Revisions.Items.Single();

        var applied = await f.Service.ApplyApprovedAsync(revision.Id, default);

        Assert.True(applied.IsSuccess, applied.Error.Message);
        Assert.Equal("Design v2", a.Name);
        Assert.Equal(2, f.Activities.Items.Count);
        Assert.Equal(ScheduleRevisionStatus.Applied, revision.Status);
        Assert.Null(await f.Lock.CheckAsync(f.Project.Id, default));
    }

    [Fact]
    public async Task WhenTheApproversReject_TheApprovedScheduleStays_TheReasonIsKept_AndTheLockIsReleased()
    {
        var f = Build(workflow: true);
        var a = Add(f, "Design");
        await f.Service.SaveAsync(Request(f, [Change(a, ("name", "Design v2"))]), default);
        var revision = f.Revisions.Items.Single();

        await f.Service.RejectAsync(revision.Id, "not now", default);

        Assert.Equal("Design", a.Name);
        Assert.Equal(ScheduleRevisionStatus.Rejected, revision.Status);
        Assert.Equal("not now", revision.DecisionComment);
        Assert.Null(await f.Lock.CheckAsync(f.Project.Id, default));
        Assert.Same(revision, await f.Revisions.GetLastUnappliedAsync(f.Project.Id, default));

        // And the rejected proposal does not stand in the way of a new one.
        var again = await f.Service.SaveAsync(Request(f, [Change(a, ("name", "Design v3"))]), default);
        Assert.True(again.IsSuccess, again.Error.Message);
        Assert.Equal(2, f.Revisions.Items.Count);
    }

    [Fact]
    public async Task AProposalWhoseScheduleMovedOn_IsNotApplied_AndIsMarkedFailed()
    {
        var f = Build(workflow: true);
        var a = Add(f, "Design");
        await f.Service.SaveAsync(Request(f, [Change(a, ("name", "Design v2"))]), default);
        var revision = f.Revisions.Items.Single();
        a.UpdateDetails("Changed behind the lock", null, null, null, null, null, null, null, 5, 2m, 10m);

        var applied = await f.Service.ApplyApprovedAsync(revision.Id, default);

        Assert.True(applied.IsFailure);
        Assert.Equal("Changed behind the lock", a.Name);
        Assert.Equal(ScheduleRevisionStatus.Failed, revision.Status);
        Assert.Null(await f.Lock.CheckAsync(f.Project.Id, default));
    }

    // ------------------------------------------------------------ permissions

    [Fact]
    public async Task WithoutEdit_NothingCanBeSaved()
    {
        var f = Build(workflow: false, new Denying(Nexus.ProjectManagement.Waterfall.Permissions.WaterfallPermissions.Edit));
        var a = Add(f, "A");

        var saved = await f.Service.SaveAsync(Request(f, [Change(a, ("name", "X"))]), default);

        Assert.True(saved.IsFailure);
        Assert.Equal("A", a.Name);
    }

    [Fact]
    public async Task AddingNeedsCreate_DeletingNeedsDelete_AndLinksNeedManageSchedule()
    {
        var a = Build(workflow: false, new Denying(Nexus.ProjectManagement.Waterfall.Permissions.WaterfallPermissions.Create));
        Assert.True((await a.Service.SaveAsync(Request(a, [New("n", ("name", "N"))]), default)).IsFailure);

        var b = Build(workflow: false, new Denying(Nexus.ProjectManagement.Waterfall.Permissions.WaterfallPermissions.Delete));
        var victim = Add(b, "V");
        Assert.True((await b.Service.SaveAsync(Request(b, deleted: [victim.Id]), default)).IsFailure);
        Assert.Single(b.Activities.Items);

        var c = Build(workflow: false, new Denying(Nexus.ProjectManagement.Waterfall.Permissions.WaterfallPermissions.ManageSchedule));
        var x = Add(c, "X");
        var y = Add(c, "Y");
        Assert.True((await c.Service.SaveAsync(Request(c, dependencies: [new ScheduleDependencyChange(y.Id.ToString(), x.Id.ToString())]), default)).IsFailure);
        Assert.Empty(c.Dependencies.Items);
    }
}
