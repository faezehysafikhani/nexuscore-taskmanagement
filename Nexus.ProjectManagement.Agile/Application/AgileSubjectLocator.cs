using NexusCore.Application.Approvals;
using Nexus.ProjectManagement.Agile.Permissions;

namespace Nexus.ProjectManagement.Agile.Application;

public sealed class AgileSubjectLocator(IAgileTaskRepository tasks) : IApprovalSubjectLocator
{
    public bool Handles(string subjectType) => subjectType == "AgileTask";

    public async Task<ApprovalSubjectLocation?> LocateAsync(string subjectType, Guid subjectId, CancellationToken cancellationToken) =>
        await tasks.GetByIdAsync(subjectId, cancellationToken) is { } task ? new ApprovalSubjectLocation(task.ProjectId, AgilePermissions.View) : null;
}
