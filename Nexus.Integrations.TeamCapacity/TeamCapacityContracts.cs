using NexusCore.SharedKernel.Results;

namespace Nexus.Integrations.TeamCapacity;

/// <summary>
/// What to measure. Capacity is per week: <see cref="Weeks"/> weeks of <see cref="WeeklyCapacityMinutes"/> are the
/// room a person has, against ALL the estimated work they still have open (the same reading as the workload page).
/// </summary>
public sealed record TeamCapacityQuery(bool IncludeIndirect, int Weeks, int? WeeklyCapacityMinutes);

/// <summary>One person below the caller and the work they carry.</summary>
public sealed record TeamCapacityRowDto(
    Guid UserId,
    string Name,
    string? PositionTitle,
    int Depth,
    int OpenTasks,
    int OverdueTasks,
    /// <summary>Open tasks with no estimate: their time is not counted, so the person may be fuller than shown.</summary>
    int UnestimatedTasks,
    /// <summary>Estimated minutes still to do (estimate minus time logged on the task; shared by the people responsible).</summary>
    int RemainingMinutes,
    int CapacityMinutes,
    /// <summary>Capacity minus remaining work; negative when over capacity.</summary>
    int FreeMinutes,
    /// <summary>Remaining work over capacity (1 = full); null when the capacity is zero.</summary>
    double? Utilization);

public sealed record TeamCapacityDto(int Weeks, int WeeklyCapacityMinutes, IReadOnlyList<TeamCapacityRowDto> People);

public interface ITeamCapacityService
{
    Task<Result<TeamCapacityDto>> GetAsync(Guid tenantId, Guid userId, TeamCapacityQuery query, CancellationToken cancellationToken);
}
