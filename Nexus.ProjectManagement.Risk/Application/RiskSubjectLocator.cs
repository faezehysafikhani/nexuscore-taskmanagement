using NexusCore.Application.Approvals;
using Nexus.ProjectManagement.RiskManagement.Permissions;

namespace Nexus.ProjectManagement.RiskManagement.Application;

public sealed class RiskSubjectLocator(IRiskRepository risks) : IApprovalSubjectLocator
{
    public bool Handles(string subjectType) => subjectType == "Risk";

    public async Task<ApprovalSubjectLocation?> LocateAsync(string subjectType, Guid subjectId, CancellationToken cancellationToken) =>
        await risks.GetByIdAsync(subjectId, cancellationToken) is { } risk ? new ApprovalSubjectLocation(risk.ProjectId, RiskPermissions.View) : null;
}
