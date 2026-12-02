using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Application.Dtos;
using Nexus.ProjectManagement.Core.Domain;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

/// <summary>
/// <see cref="IProjectOwnershipAuthorizer.CheckPermissionAsync"/> hands a project-scoped permission to the optional
/// <see cref="IProjectPermissionResolver"/>. With none installed it allows, so a host that never installs one is unchanged.
/// </summary>
public sealed class ProjectPermissionResolverTests
{
    private const string Permission = "Risks.Edit";
    private static readonly Guid Tenant = Guid.NewGuid();

    private sealed class SignedIn(Guid? user) : ICurrentUserContext
    {
        public Guid? UserId => user;
        public Guid? TenantId => Tenant;
        public string? Email => null;
        public string? IpAddress => null;
    }

    private sealed class FakeProjects(params Project[] projects) : IProjectRepository
    {
        public Task<Project?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(projects.SingleOrDefault(p => p.Id == id));
        public Task<PagedResult<Project>> ListAsync(ListProjectsRequest request, CancellationToken ct) =>
            Task.FromResult(new PagedResult<Project>(projects, request.PageNumber, request.PageSize, projects.Length));
        public Task<bool> CodeExistsAsync(Guid tenantId, string code, Guid? excludeId, CancellationToken ct) => Task.FromResult(false);
        public Task AddAsync(Project project, CancellationToken ct) => Task.CompletedTask;
        public Task RemoveAsync(Project project, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Resolver(bool answer) : IProjectPermissionResolver
    {
        public List<(Guid Project, string Permission)> Asked { get; } = [];

        public Task<bool> HasAsync(Guid projectId, string permission, CancellationToken ct)
        {
            Asked.Add((projectId, permission));
            return Task.FromResult(answer);
        }

        public Task<IReadOnlySet<string>> ListAsync(Guid projectId, CancellationToken ct) =>
            Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
    }

    private static Project NewProject() => new(Guid.NewGuid(), Tenant, "P", "P", ProjectType.Waterfall, Guid.NewGuid(), Guid.NewGuid());

    private static ProjectOwnershipAuthorizer Authorizer(Project project, Guid? user, IProjectPermissionResolver? resolver, bool enforceOwnership = false) =>
        new(new FakeProjects(project), new SignedIn(user), new ProjectOptions { EnforceOwnership = enforceOwnership }, permissionResolver: resolver);

    [Fact]
    public async Task WithNoResolverInstalled_EveryoneIsAllowed()
    {
        var project = NewProject();

        Assert.Null(await Authorizer(project, Guid.NewGuid(), null).CheckPermissionAsync(project.Id, Permission, default));
    }

    [Fact]
    public async Task TheResolversAnswerDecides()
    {
        var project = NewProject();
        var user = Guid.NewGuid();

        Assert.Null(await Authorizer(project, user, new Resolver(true)).CheckPermissionAsync(project.Id, Permission, default));
        Assert.Equal(ProjectErrors.PermissionDenied, await Authorizer(project, user, new Resolver(false)).CheckPermissionAsync(project.Id, Permission, default));
    }

    [Fact]
    public async Task TheResolverIsAskedForTheProjectAndPermissionGiven()
    {
        var project = NewProject();
        var resolver = new Resolver(true);

        await Authorizer(project, Guid.NewGuid(), resolver).CheckPermissionAsync(project.Id, Permission, default);

        Assert.Equal([(project.Id, Permission)], resolver.Asked);
    }

    [Fact]
    public async Task WithNoSignedInUser_ABackgroundJob_IsAllowed_AndTheResolverIsNotAsked()
    {
        var project = NewProject();
        var resolver = new Resolver(false);

        Assert.Null(await Authorizer(project, null, resolver).CheckPermissionAsync(project.Id, Permission, default));
        Assert.Empty(resolver.Asked);
    }

    [Fact]
    public async Task AProjectThatDoesNotExistOrCannotBeSeen_IsRefused_NotLeftOpen()
    {
        var resolver = new Resolver(false);
        var unknown = Guid.NewGuid();

        Assert.Equal(ProjectErrors.PermissionDenied, await Authorizer(NewProject(), Guid.NewGuid(), resolver).CheckPermissionAsync(unknown, Permission, default));
        Assert.Equal([(unknown, Permission)], resolver.Asked);
    }

    [Fact]
    public async Task OnceAResolverIsInstalled_ItIsTheRule_WhateverEnforceOwnershipSays()
    {
        var project = NewProject();
        var user = Guid.NewGuid();

        Assert.Equal(ProjectErrors.PermissionDenied, await Authorizer(project, user, new Resolver(false), enforceOwnership: false).CheckPermissionAsync(project.Id, Permission, default));
        Assert.Equal(ProjectErrors.PermissionDenied, await Authorizer(project, user, new Resolver(false), enforceOwnership: true).CheckPermissionAsync(project.Id, Permission, default));
    }

    [Fact]
    public async Task ServicesThatHoldTheAuthorizerAsOptional_AreAllowedWhenThereIsNone()
    {
        IProjectOwnershipAuthorizer? none = null;

        Assert.Null(await none.RequirePermissionAsync(Guid.NewGuid(), Permission, default));
    }

    [Fact]
    public async Task AnAuthorizerWrittenBeforeThePermissionCheckExisted_StillAllows()
    {
        IProjectOwnershipAuthorizer legacy = new LegacyAuthorizer();

        Assert.Null(await legacy.RequirePermissionAsync(Guid.NewGuid(), Permission, default));
    }

    private sealed class LegacyAuthorizer : IProjectOwnershipAuthorizer
    {
        public Task<Error?> CheckManageAsync(Guid projectId, CancellationToken cancellationToken) => Task.FromResult<Error?>(null);
        public Task<Error?> CheckContributeAsync(Guid projectId, CancellationToken cancellationToken) => Task.FromResult<Error?>(null);
        public Task<Error?> CheckResponsibleAsync(Guid projectId, Guid? userId, CancellationToken cancellationToken) => Task.FromResult<Error?>(null);
    }
}
