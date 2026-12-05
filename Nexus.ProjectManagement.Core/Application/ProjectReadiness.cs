using Nexus.ProjectManagement.Core.Domain;
using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.Core.Application;

/// <summary>
/// The business lock on a new project's other sections: until its FIRST charter has been approved, the schedule, backlog, risks,
/// stakeholders, documents ... of the project are not worked on. It is a business rule, not a permission: it applies to everyone,
/// administrators included, and it never grants or removes a permission. Settings, the charter, the charter's approval and the
/// internal approval paths do not ask it (that would make the first approval wait for itself).
/// </summary>
public interface IProjectReadinessGate
{
    /// <summary>The error to refuse with while the project has never had its charter approved; null when it is operational (or unknown).</summary>
    Task<Error?> RequireOperationalAsync(Guid projectId, CancellationToken cancellationToken);
}

public sealed class ProjectReadinessGate(IProjectRepository projects) : IProjectReadinessGate
{
    public async Task<Error?> RequireOperationalAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        // An unknown project is the caller's own "not found" to report.
        return project is null || ProjectReadiness.IsOperational(project.ApprovalStatus, project.Status) ? null : ProjectReadiness.NotApproved;
    }
}

public static class ProjectReadiness
{
    public static Error NotApproved { get; } = new("project.charter_not_approved",
        "این بخش پس از تأیید نهایی منشور پروژه قابل استفاده خواهد بود.");

    /// <summary>
    /// Operational = the first charter was approved. Read from the project's own model: an approved charter, or a status past Draft
    /// (the approval moves Draft to Active and an amendment sent back to approval never moves it back, so a project whose
    /// approved charter is being amended stays operational). An archived project is not locked by this rule.
    /// </summary>
    public static bool IsOperational(NexusCore.Application.Approvals.ApprovalStatus approval, ProjectStatus status) =>
        approval == NexusCore.Application.Approvals.ApprovalStatus.Approved || status != ProjectStatus.Draft;

    public static async Task<Error?> EnsureOperationalAsync(this IProjectReadinessGate? gate, Guid projectId, CancellationToken cancellationToken) =>
        gate is null ? null : await gate.RequireOperationalAsync(projectId, cancellationToken);
}
