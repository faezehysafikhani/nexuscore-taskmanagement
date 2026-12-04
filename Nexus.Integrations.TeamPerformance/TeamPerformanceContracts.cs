using NexusCore.SharedKernel.Results;

namespace Nexus.Integrations.TeamPerformance;

public sealed record PerformanceRowDto(
    Guid UserId, string Name, string? PositionTitle, int Depth,
    int Completed, int OnTime, int Late, double? AverageDaysLate, double? OnTimeRate,
    int ReturnedFromReview, int OpenNow, int OverdueNow);

public sealed record TeamPerformanceDto(DateOnly From, DateOnly To, int Days, IReadOnlyList<PerformanceRowDto> People);

public sealed record AttentionItemDto(
    Guid TaskId, string Title, Guid? PersonUserId, string? PersonName, DateOnly DueDate, string Reason, int Days, string Status);

/// <param name="Reason">"overdue": past its due date; "idle": open with no change and no time logged; "review": waiting for a decision too long; "unstarted": due very soon and not started.</param>
public sealed record TeamAttentionDto(int OverdueDays, int IdleDays, int ReviewDays, IReadOnlyList<AttentionItemDto> Items);

public interface ITeamPerformanceService
{
    Task<Result<TeamPerformanceDto>> GetPerformanceAsync(Guid tenantId, Guid userId, bool includeIndirect, int days, CancellationToken ct);
    Task<Result<TeamAttentionDto>> GetAttentionAsync(Guid tenantId, Guid userId, bool includeIndirect, int overdueDays, int idleDays, int reviewDays, CancellationToken ct);
}
