using NexusCore.Application.Approvals;

namespace Nexus.ProjectManagement.Core.Application;

/// <summary>The charter: its approval's subject is the project itself, and looking at it follows the project's own visibility.</summary>
public sealed class ProjectSubjectLocator : IApprovalSubjectLocator
{
    public bool Handles(string subjectType) => subjectType == "Project";

    public Task<ApprovalSubjectLocation?> LocateAsync(string subjectType, Guid subjectId, CancellationToken cancellationToken) =>
        Task.FromResult<ApprovalSubjectLocation?>(new ApprovalSubjectLocation(subjectId, null));
}
