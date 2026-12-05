using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Documents.Application.Dtos;
using Nexus.ProjectManagement.Documents.Domain;
using Nexus.ProjectManagement.Documents.Permissions;
using NexusCore.Application.Approvals;
using NexusCore.Application.Files;
using NexusCore.Application.Identity.Permissions;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.Documents.Application;

public sealed class ProjectDocumentService(
    IProjectDocumentRepository repository,
    IFileStorage fileStorage,
    IDocumentsUnitOfWork unitOfWork,
    IApprovalRequester approvalRequester,
    ICurrentUserContext currentUser,
    IUploadPolicyReader uploadPolicy,
    IProjectOwnershipAuthorizer? ownership = null,
    IScopedPermissionAuthorizer? permissions = null,
    IProjectReadinessGate? readiness = null) : IProjectDocumentService
{
    public async Task<Result<IReadOnlyList<ProjectDocumentDto>>> ListForProjectsAsync(ListProjectDocumentsForProjectsRequest request, CancellationToken cancellationToken)
    {
        // Only the projects whose documents the person may see; the others are left out rather than failing the list.
        var ids = (await permissions.FilterAsync(PermissionScope.Project, request.ProjectIds.Distinct(), ProjectDocumentPermissions.View, cancellationToken)).ToList();
        if (ids.Count == 0)
        {
            return Result.Success<IReadOnlyList<ProjectDocumentDto>>([]);
        }

        if (currentUser.TenantId is not { } tenantId)
        {
            return Result.Success<IReadOnlyList<ProjectDocumentDto>>([]);
        }

        var items = await ownership.VisibleAsync(await repository.ListByProjectsAsync(tenantId, ids, cancellationToken), x => x.ProjectId, x => x.ApprovalStatus == ApprovalStatus.NotSubmitted, x => x.CreatedByUserId, cancellationToken);
        return Result.Success<IReadOnlyList<ProjectDocumentDto>>(items.Select(ToDto).ToList());
    }

    /// <summary>The caller's own document; the organization comes from the signed-in user, never from a request.</summary>
    private async Task<ProjectDocument?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        currentUser.TenantId is { } tenantId ? await repository.GetByIdAsync(tenantId, id, cancellationToken) : null;

    public async Task<Result<IReadOnlyList<ProjectDocumentDto>>> ListByProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is not { } tenantId)
        {
            return Result.Failure<IReadOnlyList<ProjectDocumentDto>>(Error.Unauthorized());
        }

        if (await permissions.RequireAsync(PermissionScope.Project, projectId, ProjectDocumentPermissions.View, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<IReadOnlyList<ProjectDocumentDto>>(notAllowed);
        }

        var documents = await ownership.VisibleAsync(await repository.ListByProjectAsync(tenantId, projectId, cancellationToken), x => x.ProjectId, x => x.ApprovalStatus == ApprovalStatus.NotSubmitted, x => x.CreatedByUserId, cancellationToken);
        return Result.Success<IReadOnlyList<ProjectDocumentDto>>(documents.Select(ToDto).ToList());
    }

    public async Task<Result<ProjectDocumentDto>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var document = await FindAsync(id, cancellationToken);
        if (document is null)
        {
            return Result.Failure<ProjectDocumentDto>(Error.NotFound("Document not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, document.ProjectId, ProjectDocumentPermissions.View, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<ProjectDocumentDto>(notAllowed);
        }

        return Result.Success(ToDto(document));
    }

    public async Task<Result<ProjectDocumentDto>> UploadAsync(UploadProjectDocumentRequest request, Stream content, CancellationToken cancellationToken)
    {
        if (await permissions.RequireAsync(PermissionScope.Project, request.ProjectId, ProjectDocumentPermissions.Upload, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<ProjectDocumentDto>(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(request.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure<ProjectDocumentDto>(locked);
        }

        if (await ownership.ContributeAsync(request.ProjectId, cancellationToken) is { } denied)
        {
            return Result.Failure<ProjectDocumentDto>(denied);
        }

        if (string.IsNullOrWhiteSpace(request.Description))
        {
            return Result.Failure<ProjectDocumentDto>(Error.Validation("Description is required."));
        }

        if (currentUser.TenantId is not { } tenantId)
        {
            return Result.Failure<ProjectDocumentDto>(Error.Unauthorized());
        }

        var checkedFile = await UploadValidation.CheckAsync(uploadPolicy, tenantId, request.FileName, content, cancellationToken);
        if (checkedFile.IsFailure)
        {
            return Result.Failure<ProjectDocumentDto>(checkedFile.Error);
        }

        var stored = await fileStorage.SaveAsync(checkedFile.Value.FileName, checkedFile.Value.ContentType, content, cancellationToken);
        var document = new ProjectDocument(
            Guid.NewGuid(), tenantId, request.ProjectId, request.Description, request.DocumentType,
            stored.StorageKey, stored.FileName, stored.ContentType, stored.SizeBytes);

        await repository.AddAsync(document, cancellationToken);
        await repository.AddVersionAsync(NewVersion(document, document.CurrentVersion, comment: null), cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(ToDto(document));
    }

    public async Task<Result<ProjectDocumentDto>> UpdateAsync(Guid id, UpdateProjectDocumentRequest request, CancellationToken cancellationToken)
    {
        var document = await FindAsync(id, cancellationToken);
        if (document is null)
        {
            return Result.Failure<ProjectDocumentDto>(Error.NotFound("Document not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, document.ProjectId, ProjectDocumentPermissions.Edit, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<ProjectDocumentDto>(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(document.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure<ProjectDocumentDto>(locked);
        }

        if (await ownership.ModifyAsync(document.ProjectId, document.CreatedByUserId, cancellationToken) is { } denied)
        {
            return Result.Failure<ProjectDocumentDto>(denied);
        }

        // An item with its approvers is neither edited nor sent again until it is decided.
        if (document.ApprovalStatus == ApprovalStatus.PendingApproval)
        {
            return Result.Failure<ProjectDocumentDto>(ApprovalErrors.PendingEdit);
        }

        if (string.IsNullOrWhiteSpace(request.Description))
        {
            return Result.Failure<ProjectDocumentDto>(Error.Validation("Description is required."));
        }

        document.UpdateDescription(request.Description, request.DocumentType);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(ToDto(document));
    }

    public async Task<Result<(Stream Content, string FileName, string ContentType)>> DownloadAsync(Guid id, CancellationToken cancellationToken)
    {
        var document = await FindAsync(id, cancellationToken);
        if (document is null)
        {
            return Result.Failure<(Stream, string, string)>(Error.NotFound("Document not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, document.ProjectId, ProjectDocumentPermissions.View, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<(Stream, string, string)>(notAllowed);
        }

        var content = await fileStorage.OpenReadAsync(document.StorageKey, cancellationToken);
        if (content is null)
        {
            return Result.Failure<(Stream, string, string)>(Error.NotFound("The stored file is missing."));
        }

        return Result.Success<(Stream, string, string)>((content, document.FileName, document.ContentType));
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var document = await FindAsync(id, cancellationToken);
        if (document is null)
        {
            return Result.Failure(Error.NotFound("Document not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, document.ProjectId, ProjectDocumentPermissions.Delete, cancellationToken) is { } notAllowed)
        {
            return Result.Failure(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(document.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure(locked);
        }

        if (await ownership.ModifyAsync(document.ProjectId, document.CreatedByUserId, cancellationToken) is { } denied)
        {
            return Result.Failure(denied);
        }

        // Every version's file goes with the document, not just the current one. The current
        // file is also the newest version's, so the keys are de-duplicated.
        var versions = await repository.ListVersionsAsync(id, cancellationToken);
        foreach (var storageKey in versions.Select(version => version.StorageKey).Append(document.StorageKey).Distinct())
        {
            await fileStorage.DeleteAsync(storageKey, cancellationToken);
        }

        await repository.RemoveVersionsAsync(versions, cancellationToken);
        await repository.RemoveAsync(document, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<IReadOnlyList<ProjectDocumentVersionDto>>> ListVersionsAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var document = await FindAsync(documentId, cancellationToken);
        if (document is null)
        {
            return Result.Failure<IReadOnlyList<ProjectDocumentVersionDto>>(Error.NotFound("Document not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, document.ProjectId, ProjectDocumentPermissions.View, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<IReadOnlyList<ProjectDocumentVersionDto>>(notAllowed);
        }

        var versions = await repository.ListVersionsAsync(documentId, cancellationToken);
        var dtos = versions.Count > 0
            ? versions.Select(version => ToDto(version, document.CurrentVersion))
            // A document that predates version history: its one file is version 1.
            : [ToImplicitFirstVersionDto(document)];

        return Result.Success<IReadOnlyList<ProjectDocumentVersionDto>>(dtos.OrderByDescending(version => version.VersionNumber).ToList());
    }

    public async Task<Result<ProjectDocumentVersionDto>> UploadVersionAsync(
        Guid documentId, UploadProjectDocumentVersionRequest request, Stream content, CancellationToken cancellationToken)
    {
        var document = await FindAsync(documentId, cancellationToken);
        if (document is null)
        {
            return Result.Failure<ProjectDocumentVersionDto>(Error.NotFound("Document not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, document.ProjectId, ProjectDocumentPermissions.Upload, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<ProjectDocumentVersionDto>(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(document.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure<ProjectDocumentVersionDto>(locked);
        }

        if (await ownership.ModifyAsync(document.ProjectId, document.CreatedByUserId, cancellationToken) is { } denied)
        {
            return Result.Failure<ProjectDocumentVersionDto>(denied);
        }

        // A document pending approval may still receive a new version (the one explicit exception to the pending lock): it stays
        // pending and the approvers decide on the newest file.
        if (string.IsNullOrWhiteSpace(request.FileName))
        {
            return Result.Failure<ProjectDocumentVersionDto>(Error.Validation("File name is required."));
        }

        var stored = await fileStorage.SaveAsync(request.FileName, request.ContentType, content, cancellationToken);
        try
        {
            // A document that predates version history has no rows yet; record its current file
            // as version 1 first, so the original stays in the history instead of being orphaned.
            var existing = await repository.ListVersionsAsync(documentId, cancellationToken);
            if (existing.Count == 0)
            {
                await repository.AddVersionAsync(NewVersion(document, document.CurrentVersion, comment: null), cancellationToken);
            }

            document.ReplaceFile(stored.StorageKey, stored.FileName, stored.ContentType, stored.SizeBytes);
            var version = NewVersion(document, document.CurrentVersion, request.Comment);
            await repository.AddVersionAsync(version, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Success(ToDto(version, document.CurrentVersion));
        }
        catch
        {
            // Nothing references the new file if the save failed; do not leave it behind.
            await fileStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);
            throw;
        }
    }

    public async Task<Result<(Stream Content, string FileName, string ContentType)>> DownloadVersionAsync(
        Guid documentId, int versionNumber, CancellationToken cancellationToken)
    {
        var document = await FindAsync(documentId, cancellationToken);
        if (document is null)
        {
            return Result.Failure<(Stream, string, string)>(Error.NotFound("Document not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, document.ProjectId, ProjectDocumentPermissions.View, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<(Stream, string, string)>(notAllowed);
        }

        var versions = await repository.ListVersionsAsync(documentId, cancellationToken);
        var version = versions.SingleOrDefault(candidate => candidate.VersionNumber == versionNumber);

        string storageKey, fileName, contentType;
        if (version is not null)
        {
            (storageKey, fileName, contentType) = (version.StorageKey, version.FileName, version.ContentType);
        }
        else if (versions.Count == 0 && versionNumber == document.CurrentVersion)
        {
            (storageKey, fileName, contentType) = (document.StorageKey, document.FileName, document.ContentType);
        }
        else
        {
            return Result.Failure<(Stream, string, string)>(Error.NotFound("Document version not found."));
        }

        var stream = await fileStorage.OpenReadAsync(storageKey, cancellationToken);
        return stream is null
            ? Result.Failure<(Stream, string, string)>(Error.NotFound("The stored file is missing."))
            : Result.Success<(Stream, string, string)>((stream, fileName, contentType));
    }

    public async Task<Result<ProjectDocumentDto>> SubmitForApprovalAsync(Guid id, CancellationToken cancellationToken)
    {
        var document = await FindAsync(id, cancellationToken);
        if (document is null)
        {
            return Result.Failure<ProjectDocumentDto>(Error.NotFound("Document not found."));
        }

        if (await permissions.RequireAsync(PermissionScope.Project, document.ProjectId, ProjectDocumentPermissions.Submit, cancellationToken) is { } notAllowed)
        {
            return Result.Failure<ProjectDocumentDto>(notAllowed);
        }

        if (await readiness.EnsureOperationalAsync(document.ProjectId, cancellationToken) is { } locked)
        {
            return Result.Failure<ProjectDocumentDto>(locked);
        }

        if (await ownership.ModifyAsync(document.ProjectId, document.CreatedByUserId, cancellationToken) is { } denied)
        {
            return Result.Failure<ProjectDocumentDto>(denied);
        }

        // An item with its approvers is neither edited nor sent again until it is decided.
        if (document.ApprovalStatus == ApprovalStatus.PendingApproval)
        {
            return Result.Failure<ProjectDocumentDto>(ApprovalErrors.AlreadyPending);
        }

        var subject = new ApprovalSubject("ProjectDocument", document.Id, document.TenantId, ScopeType: "Project", ScopeId: document.ProjectId);
        var outcome = await approvalRequester.RequestApprovalAsync(subject, cancellationToken);

        if (outcome == ApprovalRequestOutcome.Submitted)
        {
            document.MarkPendingApproval();
        }
        else
        {
            document.Approve();
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(ToDto(document));
    }

    private static ProjectDocumentVersion NewVersion(ProjectDocument document, int versionNumber, string? comment) => new(
        Guid.NewGuid(), document.TenantId, document.Id, versionNumber,
        document.StorageKey, document.FileName, document.ContentType, document.SizeBytes, comment);

    private static ProjectDocumentVersionDto ToDto(ProjectDocumentVersion version, int currentVersion) => new(
        version.Id, version.DocumentId, version.VersionNumber, version.FileName, version.ContentType, version.SizeBytes,
        version.Comment, version.VersionNumber == currentVersion, version.CreatedByUserId, version.CreatedAtUtc);

    private static ProjectDocumentVersionDto ToImplicitFirstVersionDto(ProjectDocument document) => new(
        Id: null, document.Id, document.CurrentVersion, document.FileName, document.ContentType, document.SizeBytes,
        Comment: null, IsCurrent: true, document.CreatedByUserId, document.CreatedAtUtc);

    private static ProjectDocumentDto ToDto(ProjectDocument document) => new(
        document.Id, document.TenantId, document.ProjectId, document.Description, document.DocumentType,
        document.RegisterDate, document.FileName, document.ContentType, document.SizeBytes,
        document.ApprovalStatus, document.CreatedByUserId, document.CurrentVersion);
}
