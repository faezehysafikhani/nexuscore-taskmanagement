using NexusCore.Application.Approvals;
using Nexus.ProjectManagement.Documents.Permissions;

namespace Nexus.ProjectManagement.Documents.Application;

public sealed class DocumentSubjectLocator(IProjectDocumentRepository documents) : IApprovalSubjectLocator
{
    public bool Handles(string subjectType) => subjectType == "ProjectDocument";

    public async Task<ApprovalSubjectLocation?> LocateAsync(string subjectType, Guid subjectId, CancellationToken cancellationToken) =>
        await documents.GetByIdAsync(subjectId, cancellationToken) is { } document ? new ApprovalSubjectLocation(document.ProjectId, ProjectDocumentPermissions.View) : null;
}
