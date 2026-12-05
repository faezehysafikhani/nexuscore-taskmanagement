using Nexus.ProjectManagement.Core.Application;
using NexusCore.Application.Identity.Permissions;
using Nexus.ProjectManagement.Waterfall.Permissions;
using Nexus.ProjectManagement.Waterfall.Application.Dtos;
using Nexus.ProjectManagement.Waterfall.Domain;
using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.Waterfall.Application;

public sealed class ScheduleBaselineService(
    IScheduleBaselineRepository repository,
    IScheduleService scheduleService,
    IWaterfallUnitOfWork unitOfWork,
    IProgressSnapshotRepository? progressSnapshots = null,
    TimeProvider? timeProvider = null,
    IScopedPermissionAuthorizer? permissions = null,
    IProjectReadinessGate? readiness = null) : IScheduleBaselineService
{
    /// <summary>A project's baselines are for a handful of agreed plans, not a change log.</summary>
    public const int MaxBaselinesPerProject = 50;

    public async Task<Result<IReadOnlyList<ScheduleBaselineDto>>> ListByProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (await permissions.RequireAsync(PermissionScope.Project, projectId, WaterfallPermissions.View, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<IReadOnlyList<ScheduleBaselineDto>>(notAllowed);
        }

        var baselines = await repository.ListByProjectAsync(projectId, cancellationToken);
        var activities = await repository.ListActivitiesAsync(baselines.Select(b => b.Id).ToList(), cancellationToken);
        var counts = activities.GroupBy(a => a.BaselineId).ToDictionary(g => g.Key, g => g.Count());

        return Result.Success<IReadOnlyList<ScheduleBaselineDto>>(
            baselines.OrderBy(b => b.Number).Select(b => ToDto(b, counts.GetValueOrDefault(b.Id))).ToList());
    }

    public async Task<Result<ScheduleBaselineDetailDto>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var baseline = await repository.GetByIdAsync(id, cancellationToken);
        if (baseline is null)
        {
            return Result.Failure<ScheduleBaselineDetailDto>(Error.NotFound("Baseline not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, baseline.ProjectId, WaterfallPermissions.View, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<ScheduleBaselineDetailDto>(notAllowed);
        }

        var activities = await repository.ListActivitiesAsync([id], cancellationToken);
        return Result.Success(ToDetail(baseline, activities));
    }

    public async Task<Result<ScheduleBaselineDetailDto>> CreateAsync(CreateScheduleBaselineRequest request, CancellationToken cancellationToken)
    {
        if (await permissions.RequireAsync(PermissionScope.Project, request.ProjectId, WaterfallPermissions.ManageSchedule, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<ScheduleBaselineDetailDto>(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(request.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure<ScheduleBaselineDetailDto>(locked);
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return Result.Failure<ScheduleBaselineDetailDto>(Error.Validation("Name is required."));
        }

        var existing = await repository.ListByProjectAsync(request.ProjectId, cancellationToken);
        if (existing.Count >= MaxBaselinesPerProject)
        {
            return Result.Failure<ScheduleBaselineDetailDto>(Error.Conflict($"A project can hold at most {MaxBaselinesPerProject} baselines; delete one first."));
        }

        if (!Enum.IsDefined(request.Kind))
        {
            return Result.Failure<ScheduleBaselineDetailDto>(Error.Validation("Unknown kind of copy."));
        }

        var plan = await scheduleService.GetPlanAsync(request.ProjectId, cancellationToken);
        if (plan.IsFailure)
        {
            return Result.Failure<ScheduleBaselineDetailDto>(plan.Error);
        }

        var schedule = plan.Value!.Schedule;
        if (schedule.Activities.Count == 0)
        {
            return Result.Failure<ScheduleBaselineDetailDto>(Error.Validation("A project with no activities has nothing to baseline."));
        }

        // Highest + 1: deleting baseline 2 of 3 leaves 1 and 3 and the next is 4, so "baseline 2"
        // never silently becomes a different plan. (Deleting the latest one does free its number.)
        var number = existing.Count == 0 ? 1 : existing.Max(b => b.Number) + 1;
        var baseline = new ScheduleBaseline(
            Guid.NewGuid(), request.TenantId, request.ProjectId, number, request.Name, request.Note,
            schedule.ProjectStart, schedule.ProjectFinish, request.Kind, schedule.PlannedProgress, schedule.ActualProgress);
        var responsible = plan.Value.Activities.ToDictionary(a => a.Id, a => a.ResponsibleUserId);
        var activities = schedule.Activities
            .Select(a => new ScheduleBaselineActivity(
                Guid.NewGuid(), baseline.Id, a.Id, a.ParentActivityId, a.Name, a.IsSummary, a.IsMilestone,
                a.Start, a.Finish, a.DurationDays, a.Weight, a.PlannedProgress, a.ActualProgress,
                responsible.GetValueOrDefault(a.Id), a.WbsCode))
            .ToList();

        await repository.AddAsync(baseline, activities, cancellationToken);

        // A copy kept as a record of progress also gives the S-curve its "actual" point for the day.
        if (request.Kind == BaselineKind.ProgressInformation && progressSnapshots is not null)
        {
            var today = Today();
            var snapshot = await progressSnapshots.GetByDateAsync(request.ProjectId, today, cancellationToken);
            if (snapshot is null)
            {
                await progressSnapshots.AddAsync(
                    new ProgressSnapshot(Guid.NewGuid(), request.TenantId, request.ProjectId, today, schedule.PlannedProgress, schedule.ActualProgress, request.Name),
                    cancellationToken);
            }
            else
            {
                snapshot.Refresh(schedule.PlannedProgress, schedule.ActualProgress, request.Name);
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(ToDetail(baseline, activities));
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var baseline = await repository.GetByIdAsync(id, cancellationToken);
        if (baseline is null)
        {
            return Result.Failure(Error.NotFound("Baseline not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, baseline.ProjectId, WaterfallPermissions.ManageSchedule, cancellationToken) is { } notAllowed)
        {
            return Result.Failure(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(baseline.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure(locked);
        }

        var activities = await repository.ListActivitiesAsync([id], cancellationToken);
        await repository.RemoveAsync(baseline, activities.ToList(), cancellationToken);

        // The record of progress it left on the S-curve goes with it.
        if (baseline.Kind == BaselineKind.ProgressInformation && progressSnapshots is not null)
        {
            var snapshot = await progressSnapshots.GetByDateAsync(baseline.ProjectId, DateOnly.FromDateTime(baseline.CreatedAtUtc.UtcDateTime), cancellationToken);
            if (snapshot is not null)
            {
                await progressSnapshots.RemoveAsync(snapshot, cancellationToken);
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<BaselineVarianceDto>> GetVarianceAsync(Guid id, CancellationToken cancellationToken)
    {
        var baseline = await repository.GetByIdAsync(id, cancellationToken);
        if (baseline is null)
        {
            return Result.Failure<BaselineVarianceDto>(Error.NotFound("Baseline not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, baseline.ProjectId, WaterfallPermissions.View, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<BaselineVarianceDto>(notAllowed);
        }

        var current = await scheduleService.GetScheduleAsync(baseline.ProjectId, cancellationToken);
        if (current.IsFailure)
        {
            return Result.Failure<BaselineVarianceDto>(current.Error);
        }

        var baselineActivities = await repository.ListActivitiesAsync([id], cancellationToken);
        var variances = BuildVariances(baselineActivities, current.Value!.Activities);

        return Result.Success(new BaselineVarianceDto(
            baseline.Id, baseline.Number, baseline.Name, baseline.ProjectId,
            baseline.ProjectStart, baseline.ProjectFinish, current.Value.ProjectStart, current.Value.ProjectFinish,
            Days(baseline.ProjectStart, current.Value.ProjectStart), Days(baseline.ProjectFinish, current.Value.ProjectFinish),
            variances.Count(v => v.Status == VarianceStatus.OnTrack), variances.Count(v => v.Status == VarianceStatus.Late),
            variances.Count(v => v.Status == VarianceStatus.Early), variances.Count(v => v.Status == VarianceStatus.Added),
            variances.Count(v => v.Status == VarianceStatus.Removed), variances));
    }

    private static List<ActivityVarianceDto> BuildVariances(
        IReadOnlyList<ScheduleBaselineActivity> baseline, IReadOnlyList<ScheduledActivityDto> current)
    {
        var baselineById = baseline.ToDictionary(a => a.ActivityId);
        var currentById = current.ToDictionary(a => a.Id);
        var rows = new List<ActivityVarianceDto>();

        foreach (var now in current)
        {
            if (!baselineById.TryGetValue(now.Id, out var then))
            {
                rows.Add(new ActivityVarianceDto(
                    now.Id, now.Name, now.IsSummary, now.IsMilestone, VarianceStatus.Added,
                    null, null, null, now.Start, now.Finish, now.DurationDays, null, null, null));
                continue;
            }

            var finishVariance = Days(then.EndDate, now.Finish);
            rows.Add(new ActivityVarianceDto(
                now.Id, now.Name, now.IsSummary, now.IsMilestone,
                finishVariance > 0 ? VarianceStatus.Late : finishVariance < 0 ? VarianceStatus.Early : VarianceStatus.OnTrack,
                then.StartDate, then.EndDate, then.DurationDays, now.Start, now.Finish, now.DurationDays,
                Days(then.StartDate, now.Start), finishVariance, now.DurationDays - then.DurationDays));
        }

        rows.AddRange(baseline.Where(then => !currentById.ContainsKey(then.ActivityId)).Select(then => new ActivityVarianceDto(
            then.ActivityId, then.Name, then.IsSummary, then.IsMilestone, VarianceStatus.Removed,
            then.StartDate, then.EndDate, then.DurationDays, null, null, null, null, null, null)));

        return rows.OrderBy(r => r.CurrentStart ?? r.BaselineStart).ThenBy(r => r.Name, StringComparer.Ordinal).ToList();
    }

    private DateOnly Today() => DateOnly.FromDateTime((timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime);

    private static int Days(DateOnly from, DateOnly to) => to.DayNumber - from.DayNumber;

    private static ScheduleBaselineDto ToDto(ScheduleBaseline baseline, int activityCount) => new(
        baseline.Id, baseline.TenantId, baseline.ProjectId, baseline.Number, baseline.Name, baseline.Note,
        baseline.ProjectStart, baseline.ProjectFinish, activityCount, baseline.CreatedAtUtc, baseline.CreatedByUserId,
        baseline.Kind, baseline.PlannedProgress, baseline.ActualProgress);

    private static ScheduleBaselineDetailDto ToDetail(ScheduleBaseline baseline, IReadOnlyCollection<ScheduleBaselineActivity> activities) => new(
        ToDto(baseline, activities.Count),
        activities.OrderBy(a => a.StartDate).ThenBy(a => a.Name, StringComparer.Ordinal)
            .Select(a => new BaselineActivityDto(
                a.ActivityId, a.ParentActivityId, a.Name, a.IsSummary, a.IsMilestone, a.StartDate, a.EndDate, a.DurationDays,
                a.Weight, a.PlannedProgress, a.ActualProgress, a.ResponsibleUserId, a.WbsCode))
            .ToList());
}
