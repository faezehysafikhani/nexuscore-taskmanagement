using System.Text;
using Microsoft.EntityFrameworkCore;
using Nexus.ProjectManagement.Documents.Application;
using Nexus.ProjectManagement.Documents.Application.Dtos;
using Nexus.ProjectManagement.Documents.Domain;
using Nexus.ProjectManagement.Documents.Infrastructure;
using Nexus.ProjectManagement.Documents.Permissions;
using NexusCore.Application.Approvals;
using NexusCore.Application.Files;
using NexusCore.Application.Identity.Permissions;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

/// <summary>
/// Project documents are decided per project: each operation, file downloads and versions included, asks for its own permission in the
/// document's project. Every operation also finds the document in the caller's own organization only.
/// </summary>
public sealed class DocumentProjectPermissionTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private sealed class NotConfigured : IApprovalRequester
    {
        public Task<ApprovalRequestOutcome> RequestApprovalAsync(ApprovalSubject subject, CancellationToken ct) => Task.FromResult(ApprovalRequestOutcome.NotConfigured);
    }

    private sealed class MemoryStorage : IFileStorage
    {
        private readonly Dictionary<string, byte[]> _files = [];

        public async Task<StoredFile> SaveAsync(string fileName, string contentType, Stream content, CancellationToken cancellationToken)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            var key = Guid.NewGuid().ToString("N");
            _files[key] = buffer.ToArray();
            return new StoredFile(key, fileName, contentType, buffer.Length);
        }

        public Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken) =>
            Task.FromResult<Stream?>(_files.TryGetValue(storageKey, out var bytes) ? new MemoryStream(bytes) : null);

        public Task DeleteAsync(string storageKey, CancellationToken cancellationToken)
        {
            _files.Remove(storageKey);
            return Task.CompletedTask;
        }
    }

    private sealed class Fixture
    {
        private readonly ProgrammableProjectRoles _roles = new();
        private readonly MemoryStorage _storage = new();

        public ProjectDocumentsDbContext Db { get; } = new(new DbContextOptionsBuilder<ProjectDocumentsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public Guid ProjectA { get; } = Guid.NewGuid();
        public Guid ProjectB { get; } = Guid.NewGuid();

        public Func<Guid, string, bool> Allow { get => _roles.Allow; set => _roles.Allow = value; }

        public ProjectDocumentService Documents { get; }
        public ProjectDocumentService Seed { get; }

        public Fixture(bool withDecider = true)
        {
            Documents = Service(Tenant, _roles.Authorizer(withDecider));
            Seed = Service(Tenant, null);
        }

        /// <summary>The service as a user of <paramref name="tenant"/>, asking <paramref name="permissions"/> (none: no rule).</summary>
        public ProjectDocumentService Service(Guid tenant, IScopedPermissionAuthorizer? permissions) =>
            new(new ProjectDocumentRepository(Db), _storage, Db, new NotConfigured(), new TenantUser(tenant), new UnlimitedUploads(), permissions: permissions);

        public async Task<Guid> DocumentAsync(Guid project) =>
            (await Seed.UploadAsync(Upload(project, "Charter"), File(), default)).Value!.Id;
    }

    private static UploadProjectDocumentRequest Upload(Guid project, string description) =>
        new(Tenant, project, description, ProjectDocumentType.Report, "charter.pdf", "application/pdf");

    private static MemoryStream File() => new(Encoding.UTF8.GetBytes("%PDF-1.4 charter"));

    private static Error? ErrorOf<T>(Result<T> result) => ResultErrors.Of(result);

    /// <summary>Every operation of the documents service, with the permission it needs. Delete is last: it removes the document the others use.</summary>
    private static readonly (string Permission, string Name, Func<Fixture, Guid, Task<Error?>> Run)[] Operations =
    [
        (ProjectDocumentPermissions.View, "ListByProject", async (f, _) => ErrorOf(await f.Documents.ListByProjectAsync(f.ProjectA, default))),
        (ProjectDocumentPermissions.View, "Get", async (f, id) => ErrorOf(await f.Documents.GetAsync(id, default))),
        (ProjectDocumentPermissions.View, "Download", async (f, id) => ErrorOf(await f.Documents.DownloadAsync(id, default))),
        (ProjectDocumentPermissions.View, "ListVersions", async (f, id) => ErrorOf(await f.Documents.ListVersionsAsync(id, default))),
        (ProjectDocumentPermissions.View, "DownloadVersion", async (f, id) => ErrorOf(await f.Documents.DownloadVersionAsync(id, 1, default))),
        (ProjectDocumentPermissions.Upload, "Upload", async (f, _) => ErrorOf(await f.Documents.UploadAsync(Upload(f.ProjectA, "Minutes"), File(), default))),
        (ProjectDocumentPermissions.Upload, "UploadVersion", async (f, id) => ErrorOf(await f.Documents.UploadVersionAsync(
            id, new UploadProjectDocumentVersionRequest("charter-v2.pdf", "application/pdf", "revised"), File(), default))),
        (ProjectDocumentPermissions.Edit, "Update", async (f, id) => ErrorOf(await f.Documents.UpdateAsync(
            id, new UpdateProjectDocumentRequest("Changed", ProjectDocumentType.Letter), default))),
        (ProjectDocumentPermissions.Submit, "SubmitForApproval", async (f, id) => ErrorOf(await f.Documents.SubmitForApprovalAsync(id, default))),
        (ProjectDocumentPermissions.Delete, "Delete", async (f, id) => ResultErrors.Of(await f.Documents.DeleteAsync(id, default))),
    ];

    [Fact]
    public void EveryDocumentPermission_IsDeclaredAsDecidedPerProject_AndTheTableCoversThemAll()
    {
        Assert.All(ProjectDocumentPermissions.All, permission => Assert.Equal(PermissionScope.Project, permission.Scope));
        Assert.Equal(ProjectDocumentPermissions.All.Select(p => p.Name).Order(), Operations.Select(o => o.Permission).Distinct().Order());
    }

    [Fact]
    public async Task WhenTheUserHoldsNothingInTheProject_EveryOperationIsDenied_AndNothingChanges()
    {
        var f = new Fixture();
        var id = await f.DocumentAsync(f.ProjectA);

        foreach (var (_, name, run) in Operations)
        {
            Assert.True(ProgrammableProjectRoles.Denied == await run(f, id), $"{name} was not denied");
        }

        var unchanged = (await f.Seed.GetAsync(id, default)).Value!;
        Assert.Equal(1, await f.Db.Set<ProjectDocument>().CountAsync());
        Assert.Equal("Charter", unchanged.Description);
        Assert.Single((await f.Seed.ListVersionsAsync(id, default)).Value!);
    }

    [Fact]
    public async Task EachOperation_NeedsExactlyItsOwnPermission()
    {
        foreach (var held in ProjectDocumentPermissions.All.Select(p => p.Name))
        {
            var f = new Fixture { Allow = (_, asked) => asked == held };
            var id = await f.DocumentAsync(f.ProjectA);

            foreach (var (needs, name, run) in Operations)
            {
                var error = await run(f, id);
                Assert.True((error == ProgrammableProjectRoles.Denied) == (needs != held), $"{name} with only {held} held: {error?.Code ?? "allowed"}");
            }
        }
    }

    [Fact]
    public async Task ListsThatSpanProjects_KeepOnlyTheProjectsTheUserMayView()
    {
        var f = new Fixture();
        f.Allow = (project, permission) => permission == ProjectDocumentPermissions.View && project == f.ProjectA;
        var mine = await f.DocumentAsync(f.ProjectA);
        await f.DocumentAsync(f.ProjectB);

        var listed = (await f.Documents.ListForProjectsAsync(new ListProjectDocumentsForProjectsRequest([f.ProjectA, f.ProjectB]), default)).Value!;

        Assert.Equal([mine], listed.Select(document => document.Id));
    }

    [Fact]
    public async Task AnotherOrganizationsDocumentVersions_AreNotFound_EvenWhereNoProjectRolesAreInstalled()
    {
        // The version operations read the document like every other operation: in the caller's own organization.
        var f = new Fixture();
        var id = await f.DocumentAsync(f.ProjectA);
        var stranger = f.Service(Guid.NewGuid(), null);

        Assert.Equal("not_found", ErrorOf(await stranger.ListVersionsAsync(id, default))!.Code);
        Assert.Equal("not_found", ErrorOf(await stranger.DownloadVersionAsync(id, 1, default))!.Code);
        Assert.Equal("not_found", ErrorOf(await stranger.UploadVersionAsync(
            id, new UploadProjectDocumentVersionRequest("x.pdf", "application/pdf", null), File(), default))!.Code);
        Assert.Single((await f.Seed.ListVersionsAsync(id, default)).Value!);
    }

    [Fact]
    public async Task WithNoDeciderInstalled_NothingIsAsked_AndEveryOperationWorksAsBefore()
    {
        var f = new Fixture(withDecider: false);
        var id = await f.DocumentAsync(f.ProjectA);

        foreach (var (_, name, run) in Operations)
        {
            Assert.True(await run(f, id) != ProgrammableProjectRoles.Denied, $"{name} was denied with no decider installed");
        }
    }
}
