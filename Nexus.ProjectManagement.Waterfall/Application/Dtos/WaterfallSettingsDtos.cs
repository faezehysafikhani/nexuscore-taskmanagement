using Nexus.ProjectManagement.Waterfall.Domain;

namespace Nexus.ProjectManagement.Waterfall.Application.Dtos;

/// <summary>How a project weighs and plans its activities. IsDefault = the project has not set any of it.</summary>
public sealed record WaterfallSettingsDto(
    Guid ProjectId, WeightingMode Weighting, int TimeFactor, int CostFactor, int ComplexityFactor,
    PlannedProgressMode PlannedProgress, bool IsDefault);

/// <summary>The three factors only count for <see cref="WeightingMode.Combined"/>, where they must add up to 100.</summary>
public sealed record SaveWaterfallSettingsRequest(
    Guid TenantId, Guid ProjectId, WeightingMode Weighting, int TimeFactor, int CostFactor, int ComplexityFactor,
    PlannedProgressMode PlannedProgress);

public sealed record WaterfallSettingsForProjectsRequest(IReadOnlyList<Guid> ProjectIds);

/// <summary>Everything a screen needs to show a project's plan: the activities as stored, their dependencies, the calculated
/// schedule (dates, float, critical path, weights, progress) and the project's weighting / planning settings.
/// <para>A screen that edits the plan also gets: Version (what a save must quote - see ScheduleVersion), Pending (a saved change set still
/// with the approvers: the schedule is locked), LastUnapplied (the newest one that was refused, kept so it can be corrected and sent
/// again) and WorkingDays (the project's work calendar as one character per day from WorkingDaysFrom: 1 = working day, 0 = not), so
/// the screen counts working days exactly as the server does. RollUpSummaryWeights and ProjectStartDate are what the calculation also reads. They are only filled by the single-project plan.</para></summary>
public sealed record ProjectPlanDto(
    Guid ProjectId, WaterfallSettingsDto Settings, IReadOnlyList<ActivityDto> Activities,
    IReadOnlyList<ActivityDependencyDto> Dependencies, ScheduleDto Schedule,
    string? Version = null, ScheduleRevisionSummaryDto? Pending = null, ScheduleRevisionSummaryDto? LastUnapplied = null,
    DateOnly? WorkingDaysFrom = null, string? WorkingDays = null, bool RollUpSummaryWeights = false, DateOnly? ProjectStartDate = null);

public sealed record ProjectPlansForProjectsRequest(IReadOnlyList<Guid> ProjectIds);
