using NexusCore.Application.Approvals;
using Nexus.ProjectManagement.StakeholderManagement.Permissions;

namespace Nexus.ProjectManagement.StakeholderManagement.Application;

public sealed class StakeholderSubjectLocator(IStakeholderRepository stakeholders) : IApprovalSubjectLocator
{
    public bool Handles(string subjectType) => subjectType == "Stakeholder";

    public async Task<ApprovalSubjectLocation?> LocateAsync(string subjectType, Guid subjectId, CancellationToken cancellationToken) =>
        await stakeholders.GetByIdAsync(subjectId, cancellationToken) is { } item ? new ApprovalSubjectLocation(item.ProjectId, StakeholderPermissions.View) : null;
}
