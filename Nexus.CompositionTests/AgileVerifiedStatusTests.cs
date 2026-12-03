using Nexus.ProjectManagement.Agile.Application;
using Nexus.ProjectManagement.Agile.Application.Dtos;
using Nexus.ProjectManagement.Agile.Application.EventHandlers;
using Nexus.ProjectManagement.Agile.Domain;
using Nexus.ProjectManagement.Agile.Permissions;
using NexusCore.Application.Approvals;

namespace Nexus.CompositionTests;

/// <summary>
/// A task's status report is decided by its approver, who need not have a role in the project; and a reporter holding only the permission
/// to report may see their own report through. Neither is asked for the per-project permission to edit tasks.
/// </summary>
public sealed class AgileVerifiedStatusTests
{
    private sealed class Submissions : IAgileTaskStatusSubmissionRepository
    {
        public List<AgileTaskStatusSubmission> Items { get; } = [];
        public Task<AgileTaskStatusSubmission?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(Items.SingleOrDefault(s => s.Id == id));
        public Task<IReadOnlyList<AgileTaskStatusSubmission>> ListByProjectsAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AgileTaskStatusSubmission>>(Items.Where(s => projectIds.Contains(s.ProjectId)).ToList());
        public Task<IReadOnlyList<AgileTaskStatusSubmission>> ListByTaskAsync(Guid taskId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AgileTaskStatusSubmission>>(Items.Where(s => s.TaskId == taskId).ToList());
        public Task AddAsync(AgileTaskStatusSubmission submission, CancellationToken ct) { Items.Add(submission); return Task.CompletedTask; }
    }

    private sealed class Submitting : IApprovalRequester
    {
        public Task<ApprovalRequestOutcome> RequestApprovalAsync(ApprovalSubject subject, CancellationToken ct) => Task.FromResult(ApprovalRequestOutcome.Submitted);
    }

    private sealed record Setup(AgileFixture Fixture, ProgrammableProjectRoles Roles, AgileTaskService Tasks, AgileTaskStatusSubmissionService Reports, Submissions Submissions);

    /// <summary>The fixture's data, with the task and report services asking <paramref name="roles"/> in the project.</summary>
    private static Setup Build(IApprovalRequester approvals)
    {
        var f = new AgileFixture();
        var roles = new ProgrammableProjectRoles();
        var tasks = new AgileTaskService(f.Tasks, new FakeAgileUnitOfWork(), new NotConfiguredApprovalRequester(), f.Sprints, f.Checklist, f.Tracker, roles.Authorizer());
        var submissions = new Submissions();
        var reports = new AgileTaskStatusSubmissionService(submissions, f.Tasks, tasks, new FakeAgileUnitOfWork(), approvals, roles.Authorizer());
        return new Setup(f, roles, tasks, reports, submissions);
    }

    [Fact]
    public async Task AnApproverWithNoRoleInTheProject_StillMovesTheTask_WhenTheyApproveTheReport()
    {
        var s = Build(new Submitting());
        var task = await s.Fixture.AddTaskAsync("A");
        s.Roles.Allow = (_, permission) => permission == AgilePermissions.SubmitStatus;
        var report = (await s.Reports.SubmitAsync(new SubmitAgileTaskStatusRequest(AgileFixture.Tenant, s.Fixture.ProjectId, task.Id, AgileTaskStatus.InProgress, null), default)).Value!;
        Assert.Equal(ApprovalStatus.PendingApproval, report.ApprovalStatus);

        // The approver holds nothing in this project.
        s.Roles.Allow = (_, _) => false;
        await new AgileTaskStatusApprovalGrantedHandler(s.Submissions, s.Tasks, new FakeAgileUnitOfWork())
            .HandleAsync(new ApprovalGranted("AgileTaskStatus", report.Id, AgileFixture.Tenant, null, null), default);

        Assert.Equal(AgileTaskStatus.InProgress, s.Fixture.Tasks.Items.Single().Status);
        Assert.Equal(ApprovalStatus.Approved, s.Submissions.Items.Single().ApprovalStatus);
    }

    [Fact]
    public async Task AReporterHoldingOnlyTheReportPermission_SeesTheTaskMove_WithNoApprovalBackend_ButCannotMoveItDirectly()
    {
        var s = Build(new NotConfiguredApprovalRequester());
        var task = await s.Fixture.AddTaskAsync("A");
        s.Roles.Allow = (_, permission) => permission == AgilePermissions.SubmitStatus;

        var report = await s.Reports.SubmitAsync(new SubmitAgileTaskStatusRequest(AgileFixture.Tenant, s.Fixture.ProjectId, task.Id, AgileTaskStatus.Done, null), default);

        Assert.True(report.IsSuccess);
        Assert.Equal(AgileTaskStatus.Done, s.Fixture.Tasks.Items.Single().Status);
        Assert.Equal(ProgrammableProjectRoles.Denied, ResultErrors.Of(await s.Tasks.ChangeStatusAsync(task.Id, new ChangeAgileTaskStatusRequest(AgileTaskStatus.ToDo), default)));
    }

    [Fact]
    public async Task WithoutTheReportPermission_NoReportIsMade()
    {
        var s = Build(new NotConfiguredApprovalRequester());
        var task = await s.Fixture.AddTaskAsync("A");

        var report = await s.Reports.SubmitAsync(new SubmitAgileTaskStatusRequest(AgileFixture.Tenant, s.Fixture.ProjectId, task.Id, AgileTaskStatus.Done, null), default);

        Assert.Equal(ProgrammableProjectRoles.Denied, ResultErrors.Of(report));
        Assert.Empty(s.Submissions.Items);
        Assert.Equal(AgileTaskStatus.ToDo, s.Fixture.Tasks.Items.Single().Status);
    }
}
