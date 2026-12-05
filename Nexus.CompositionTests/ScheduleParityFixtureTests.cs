using System.Text.Json;
using Nexus.ProjectManagement.Core.Domain;
using Nexus.ProjectManagement.Waterfall;
using Nexus.ProjectManagement.Waterfall.Application;
using Nexus.ProjectManagement.Waterfall.Application.Scheduling;
using Nexus.ProjectManagement.Waterfall.Domain;

namespace Nexus.CompositionTests;

/// <summary>
/// Produces the plans the browser's calculator (services/schedule/scheduleCalculator.ts) is checked against: each scenario's input and the
/// server's own answer. Set WRITE_SCHEDULE_FIXTURES to a file path to (re)write the fixture file the frontend test reads.
/// </summary>
public sealed class ScheduleParityFixtureTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private sealed class Calendar : IWorkingDayCalendar
    {
        public bool IsWorkingDay(DateOnly date) =>
            date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && date != new DateOnly(2026, 3, 11) && date != new DateOnly(2026, 4, 1);
    }

    private sealed class Settings : IWaterfallSettingsRepository
    {
        public WaterfallProjectSettings? Item;
        public Task<WaterfallProjectSettings?> GetAsync(Guid projectId, CancellationToken ct) => Task.FromResult(Item);
        public Task<IReadOnlyList<WaterfallProjectSettings>> ListAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<WaterfallProjectSettings>>(Item is null ? [] : [Item]);
        public Task AddAsync(WaterfallProjectSettings settings, CancellationToken ct) { Item = settings; return Task.CompletedTask; }
    }

    private sealed record Scenario(string Name, bool Calendar, WeightingMode Weighting, PlannedProgressMode Planned, bool RollUp, Action<Builder> Build);

    private sealed class Builder(Project project, FakeActivityRepository activities, FakeDependencyRepository dependencies)
    {
        private int _position;
        public Activity Add(string name, int? days, Guid? parent = null, decimal weight = 0, decimal? cost = null, ActivityLevel? complexity = null,
            DateOnly? start = null, bool milestone = false, decimal actual = 0, decimal planned = 0)
        {
            var a = new Activity(Guid.NewGuid(), Tenant, project.Id, name, parent);
            a.UpdateDetails(name, null, parent, null, null, null, start, null, days, 3m, weight);
            a.SetEstimates(cost, null, complexity);
            a.SetPosition(_position++);
            if (milestone) { a.SetMilestone(true); }
            if (actual > 0 || planned > 0) { a.UpdateProgress(planned, actual); }
            activities.Items.Add(a);
            return a;
        }

        public void Link(Activity p, Activity s, DependencyType type = DependencyType.FinishToStart, int lag = 0) =>
            dependencies.Items.Add(new ActivityDependency(Guid.NewGuid(), Tenant, project.Id, p.Id, s.Id, type, lag));
    }

    private static readonly Scenario[] Scenarios =
    [
        new("chain", false, WeightingMode.Manual, PlannedProgressMode.Stored, false, b =>
        {
            var a = b.Add("A", 3, weight: 30, actual: 50); var c = b.Add("B", 4, weight: 30); var d = b.Add("C", 2, weight: 40);
            b.Link(a, c); b.Link(c, d, lag: 1);
        }),
        new("all link types with lags", false, WeightingMode.Manual, PlannedProgressMode.Stored, false, b =>
        {
            var a = b.Add("A", 5, weight: 25); var s = b.Add("SS", 3, weight: 25); var f = b.Add("FF", 6, weight: 25); var x = b.Add("SF", 2, weight: 25);
            b.Link(a, s, DependencyType.StartToStart, 2); b.Link(a, f, DependencyType.FinishToFinish, 1); b.Link(s, x, DependencyType.StartToFinish, 4);
        }),
        new("hierarchy and milestones", false, WeightingMode.Manual, PlannedProgressMode.Stored, false, b =>
        {
            var p1 = b.Add("Phase 1", null, weight: 50); var t1 = b.Add("T1", 4, p1.Id, 20, actual: 100); var t2 = b.Add("T2", 6, p1.Id, 30, actual: 40);
            var p2 = b.Add("Phase 2", null, weight: 50); var t3 = b.Add("T3", 3, p2.Id, 25); var m = b.Add("Done", null, p2.Id, 25, milestone: true);
            var sub = b.Add("Sub", null, t3.Id, 0);
            b.Link(t1, t2); b.Link(t2, t3); b.Link(t3, m);
        }),
        new("work calendar", true, WeightingMode.Manual, PlannedProgressMode.Stored, false, b =>
        {
            var a = b.Add("A", 7, weight: 50, start: new DateOnly(2026, 3, 6)); var c = b.Add("B", 9, weight: 50); b.Link(a, c, lag: 2);
        }),
        new("weighting time", false, WeightingMode.Time, PlannedProgressMode.Stored, false, b => Mixed(b)),
        new("weighting cost", false, WeightingMode.Cost, PlannedProgressMode.Stored, false, b => Mixed(b)),
        new("weighting complexity", false, WeightingMode.Complexity, PlannedProgressMode.Stored, false, b => Mixed(b)),
        new("weighting combined", true, WeightingMode.Combined, PlannedProgressMode.Stored, false, b => Mixed(b)),
        new("planned continuous", true, WeightingMode.Time, PlannedProgressMode.Continuous, false, b => Mixed(b)),
        new("planned zero-hundred", false, WeightingMode.Manual, PlannedProgressMode.ZeroHundred, true, b => Mixed(b)),
        new("roll-up option", false, WeightingMode.Manual, PlannedProgressMode.Continuous, true, b => Mixed(b)),
        new("no durations", false, WeightingMode.Manual, PlannedProgressMode.Stored, false, b => { b.Add("Undated", null, weight: 100); }),
    ];

    private static void Mixed(Builder b)
    {
        var p = b.Add("Phase", null, weight: 10);
        var a = b.Add("A", 4, p.Id, 30, cost: 1000, complexity: ActivityLevel.High, actual: 25);
        var c = b.Add("B", 8, p.Id, 30, cost: 3000, complexity: ActivityLevel.Low);
        var d = b.Add("C", 5, weight: 40, cost: 500, start: new DateOnly(2026, 3, 9));
        b.Link(a, c, DependencyType.StartToStart, 1);
    }

    private static async Task<object> RunAsync(Scenario scenario)
    {
        var project = new Project(Guid.NewGuid(), Tenant, "P", "P1", ProjectType.Waterfall);
        project.UpdateDetails("P", "P1", null, null, null, null, new DateOnly(2026, 3, 2), null, null, null, null, null, null, null, null);
        var activities = new FakeActivityRepository();
        var dependencies = new FakeDependencyRepository();
        scenario.Build(new Builder(project, activities, dependencies));
        var settings = new Settings();
        var stored = new WaterfallProjectSettings(Guid.NewGuid(), Tenant, project.Id);
        stored.Set(scenario.Weighting, 40, 30, 30, scenario.Planned);
        settings.Item = stored;
        var options = new WaterfallOptions { RollUpSummaryWeights = scenario.RollUp };
        var today = new DateTimeOffset(2026, 3, 12, 9, 0, 0, TimeSpan.Zero);
        var service = new ScheduleService(
            activities, dependencies, new FakeProjectRepository(project),
            new FakeCalendarProvider(scenario.Calendar ? new Calendar() : null), new FakeWaterfallUnitOfWork(),
            new FixedTimeProvider(today), settings, options, new EmptyRevisions());
        var plan = await service.GetPlanAsync(project.Id, true, default);
        Assert.True(plan.IsSuccess, plan.Error.Message);
        return new { name = scenario.Name, today = "2026-03-12", plan = plan.Value };
    }

    private sealed class EmptyRevisions : IScheduleRevisionRepository
    {
        public Task<ScheduleRevision?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult<ScheduleRevision?>(null);
        public Task<ScheduleRevision?> GetPendingAsync(Guid projectId, CancellationToken ct) => Task.FromResult<ScheduleRevision?>(null);
        public Task<ScheduleRevision?> GetLastUnappliedAsync(Guid projectId, CancellationToken ct) => Task.FromResult<ScheduleRevision?>(null);
        public Task<bool> HasPendingAsync(Guid projectId, CancellationToken ct) => Task.FromResult(false);
        public Task AddAsync(ScheduleRevision revision, CancellationToken ct) => Task.CompletedTask;
    }

    [Fact]
    public async Task TheServerPlansForTheBrowserCalculator_AreProduced()
    {
        var all = new List<object>();
        foreach (var scenario in Scenarios) { all.Add(await RunAsync(scenario)); }

        var json = JsonSerializer.Serialize(all, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = false });
        Assert.Contains("\"schedule\"", json);
        if (Environment.GetEnvironmentVariable("WRITE_SCHEDULE_FIXTURES") is { Length: > 0 } path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, json);
        }
    }
}
