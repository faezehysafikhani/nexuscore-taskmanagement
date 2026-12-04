using NexusCore.SharedKernel.Results;

namespace Nexus.TaskManagement.Application.Insights;

// Read-only views for managers (commercial edition: ExecutiveDashboard, AuditTrail, and the
// dependency graph under TaskPlanning). They only read what the module already keeps; nothing
// here writes, and nothing needs a schema change.

/// <summary>One "A cannot finish before B" link between two tasks the caller may see.</summary>
public sealed record DependencyEdgeDto(Guid TaskId, Guid BlockedByTaskId);

public sealed record DependencyGraphDto(IReadOnlyList<DependencyEdgeDto> Edges);

/// <summary>Completed tasks of one week and how many of them were done by their due date.</summary>
public sealed record InsightsTrendPointDto(DateOnly WeekStart, int Completed, int OnTime);

public sealed record InsightsPersonLoadDto(Guid UserId, string Name, int Open, int Overdue);

/// <summary>
/// The organization at a glance, over the tasks the caller may see (the module's own access
/// filter decides which: a task administrator sees all of them, a manager their people's).
/// </summary>
public sealed record InsightsOverviewDto(
    DateOnly Today,
    int Open,
    int Overdue,
    int InReview,
    int Completed90Days,
    int OnTime90Days,
    int SlaTracked,
    int SlaBreached30Days,
    IReadOnlyList<InsightsTrendPointDto> Trend,
    IReadOnlyList<InsightsPersonLoadDto> MostOverdue);

public sealed record AuditFeedQuery(
    int PageNumber,
    int PageSize,
    string? Search,
    Guid? UserId,
    DateTimeOffset? FromUtc,
    DateTimeOffset? ToUtc,
    bool AllEntities,
    bool NewestFirst);

public sealed record AuditFeedEntryDto(
    Guid Id,
    DateTimeOffset OccurredAtUtc,
    Guid? UserId,
    string? UserName,
    string Action,
    string? EntityName,
    string? EntityId,
    string? TaskTitle,
    string? Details,
    string? IpAddress);

public interface ITaskInsightsService
{
    Task<Result<DependencyGraphDto>> GetDependencyGraphAsync(CancellationToken cancellationToken);

    Task<Result<InsightsOverviewDto>> GetOverviewAsync(CancellationToken cancellationToken);
}

/// <summary>Who changed what on the tasks, read back from the shared audit log.</summary>
public interface ITaskAuditFeed
{
    Task<Result<PagedResult<AuditFeedEntryDto>>> ListAsync(AuditFeedQuery query, CancellationToken cancellationToken);
}
