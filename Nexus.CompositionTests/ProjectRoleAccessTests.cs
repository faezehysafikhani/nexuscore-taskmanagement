using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nexus.Integrations.ProjectAccess;
using Nexus.Integrations.ProjectAccess.Application;
using Nexus.Integrations.ProjectAccess.Application.Dtos;
using Nexus.Integrations.ProjectAccess.Domain;
using Nexus.Integrations.ProjectAccess.Infrastructure;
using Nexus.Integrations.ProjectAccess.Permissions;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Application.Dtos;
using Nexus.ProjectManagement.Core.Domain;
using Nexus.ProjectManagement.Core.Permissions;
using NexusCore.Application.Identity.Permissions;
using NexusCore.SharedKernel.Interfaces;
using NexusCore.SharedKernel.Results;

namespace Nexus.CompositionTests;

/// <summary>
/// Project roles: what the owner, the manager and a team member may do in one project comes from the tenant's template for
/// the role, changed only where the project differs - and only for permissions a module declares per project.
/// </summary>
public sealed class ProjectRoleAccessTests
{
    private const string RisksView = "Risks.View";
    private const string RisksEdit = "Risks.Edit";
    private const string TeamManage = "Team.ManageMembers";
    private const string GlobalPermission = "Projects.Create";

    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Manager = Guid.NewGuid();
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid TeamMember = Guid.NewGuid();
    private static readonly Guid Outsider = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    private sealed class Catalog(params PermissionDefinition[] permissions) : IPermissionCatalog
    {
        public IReadOnlyList<PermissionDefinition> GetPermissions() => permissions;
    }

    private static readonly IPermissionCatalog Declared = new Catalog(
        new PermissionDefinition(RisksView, "RiskManagement", "مشاهده فهرست ریسک‌ها", PermissionScope.Project),
        new PermissionDefinition(RisksEdit, "RiskManagement", "ویرایش ریسک‌ها", PermissionScope.Project),
        new PermissionDefinition(TeamManage, "ProjectTeam", "افزودن یا حذف اعضای تیم پروژه", PermissionScope.Project),
        new PermissionDefinition(GlobalPermission, "ProjectManagement", "ایجاد پروژه"),
        new PermissionDefinition(ProjectAccessPermissions.ManageTemplates, "ProjectAccess", "مدیریت دسترسی پیش‌فرض نقش‌های پروژه"),
        new PermissionDefinition(ProjectAccessPermissions.ManageProject, "ProjectAccess", "تعیین دسترسی نقش‌ها در همین پروژه", PermissionScope.Project),
        new PermissionDefinition(ProjectAccessPermissions.View, "ProjectAccess", "مشاهده دسترسی نقش‌ها در همین پروژه", PermissionScope.Project));

    private sealed class SignedIn(Guid? user, Guid tenant, params string[] permissions) : ICurrentUserContext
    {
        public Guid? UserId => user;
        public Guid? TenantId => tenant;
        public string? Email => null;
        public string? IpAddress => null;
        public bool HasPermission(string permission) => permissions.Contains(permission);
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

    private sealed class Team(Guid project, params Guid[] users) : IProjectMembershipReader
    {
        public Task<IReadOnlySet<Guid>> ListProjectIdsForUserAsync(Guid tenantId, Guid userId, CancellationToken ct) =>
            Task.FromResult<IReadOnlySet<Guid>>(users.Contains(userId) ? new HashSet<Guid> { project } : new HashSet<Guid>());
    }

    private static Project NewProject(Guid? tenant = null) =>
        new(Guid.NewGuid(), tenant ?? Tenant, "P", "P", ProjectType.Waterfall, Manager, Owner);

    private static ProjectAccessDbContext NewDatabase() =>
        new(new DbContextOptionsBuilder<ProjectAccessDbContext>().UseInMemoryDatabase("access-" + Guid.NewGuid()).Options);

    /// <summary>One request: a resolver and a service for <paramref name="user"/> over the shared <paramref name="db"/>.</summary>
    private sealed record Request(ProjectPermissionResolver Resolver, ProjectAccessService Service, ProjectAccessDbContext Db);

    private static Request As(
        ProjectAccessDbContext db, Project project, Guid user, string[]? permissions = null, Guid[]? teamMembers = null,
        Guid? tenant = null, IPermissionCatalog? catalog = null)
    {
        var catalogs = new[] { catalog ?? Declared };
        var scoped = new ProjectScopedPermissions(catalogs);
        var current = new SignedIn(user, tenant ?? Tenant, permissions ?? []);
        var repository = new ProjectAccessRepository(db);
        var projects = new FakeProjects(project);
        var resolver = new ProjectPermissionResolver(projects, repository, scoped, new PermissionScopeMap(catalogs), current, new Team(project.Id, teamMembers ?? [TeamMember]));
        return new Request(resolver, new ProjectAccessService(repository, db, projects, scoped, resolver, current), db);
    }

    private static async Task<HashSet<string>> HeldAsync(Request request, Project project) =>
        (await request.Resolver.ListAsync(project.Id, default)).ToHashSet();

    // ---------------------------------------------------------------- the built-in defaults

    [Fact]
    public async Task WithoutAStoredTemplate_TheOwnerAndManagerHoldEveryProjectPermission_AndAMemberOnlyViews()
    {
        using var db = NewDatabase();
        var project = NewProject();

        var manager = await HeldAsync(As(db, project, Manager), project);
        var owner = await HeldAsync(As(db, project, Owner), project);
        var member = await HeldAsync(As(db, project, TeamMember), project);

        Assert.Equal(new[] { RisksView, RisksEdit, TeamManage, ProjectAccessPermissions.ManageProject, ProjectAccessPermissions.View }.Order(), manager.Order());
        Assert.Equal(manager.Order(), owner.Order());
        Assert.Equal(new[] { RisksView, ProjectAccessPermissions.View }.Order(), member.Order());
        Assert.Empty(await HeldAsync(As(db, project, Outsider), project));
    }

    [Fact]
    public async Task APermissionDecidedGlobally_IsTheUsersOwnGrant_NotTheProjectRoles()
    {
        using var db = NewDatabase();
        var project = NewProject();

        Assert.False(await As(db, project, Manager).Resolver.HasAsync(project.Id, GlobalPermission, default));
        Assert.True(await As(db, project, Outsider, [GlobalPermission]).Resolver.HasAsync(project.Id, GlobalPermission, default));
    }

    [Fact]
    public async Task AnAdministrator_HoldsEveryProjectPermission_InAnyProject()
    {
        using var db = NewDatabase();
        var project = NewProject();

        var held = await HeldAsync(As(db, project, Admin, [ProjectPermissions.ManageAll]), project);

        Assert.Equal(new[] { RisksView, RisksEdit, TeamManage, ProjectAccessPermissions.ManageProject, ProjectAccessPermissions.View }.Order(), held.Order());
    }

    [Fact]
    public async Task AsTheProjectDecider_AnUnknownProjectIsRefused_AndABackgroundJobIsAllowed()
    {
        using var db = NewDatabase();
        var project = NewProject();

        Assert.Equal(PermissionScope.Project, As(db, project, Manager).Resolver.Scope);
        Assert.False(await As(db, project, Admin, [ProjectPermissions.ManageAll]).Resolver.HasAsync(Guid.NewGuid(), RisksView, default));
        Assert.True(await AsBackgroundJob(db, project).HasAsync(project.Id, RisksEdit, default));
    }

    private static ProjectPermissionResolver AsBackgroundJob(ProjectAccessDbContext db, Project project)
    {
        var catalogs = new[] { Declared };
        return new ProjectPermissionResolver(new FakeProjects(project), new ProjectAccessRepository(db), new ProjectScopedPermissions(catalogs),
            new PermissionScopeMap(catalogs), new NoUser(), new Team(project.Id));
    }

    private sealed class NoUser : ICurrentUserContext
    {
        public Guid? UserId => null;
        public Guid? TenantId => null;
        public string? Email => null;
        public string? IpAddress => null;
    }

    [Fact]
    public async Task AUserOfAnotherTenant_HoldsNothing_EvenAsTheProjectsManager()
    {
        using var db = NewDatabase();
        var project = NewProject();

        Assert.Empty(await HeldAsync(As(db, project, Manager, tenant: Guid.NewGuid()), project));
    }

    // ---------------------------------------------------------------- the tenant's template

    [Fact]
    public async Task OnceATemplateIsEdited_ItIsUsedInsteadOfTheDefaults()
    {
        using var db = NewDatabase();
        var project = NewProject();

        var saved = await As(db, project, Admin).Service.SetTemplateAsync(ProjectRoleKeys.Member, new SetRoleTemplateRequest([RisksEdit]), default);

        Assert.True(saved.IsSuccess);
        Assert.True(saved.Value!.IsCustomized);
        Assert.Equal([RisksEdit], await HeldAsync(As(db, project, TeamMember), project));
        // The other roles were stored with the defaults they had, so they hold what they held.
        Assert.Contains(RisksEdit, await HeldAsync(As(db, project, Manager), project));
        Assert.Equal(ProjectRoleKeys.All.Count, await db.Roles.CountAsync());
    }

    [Fact]
    public async Task ATemplateCannotNameAGlobalOrUnknownPermission_AndNothingIsStored()
    {
        using var db = NewDatabase();
        var project = NewProject();
        var service = As(db, project, Admin).Service;

        var result = await service.SetTemplateAsync(ProjectRoleKeys.Member, new SetRoleTemplateRequest([RisksView, GlobalPermission, "No.Such"]), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("validation.error", result.Error.Code);
        Assert.Contains(GlobalPermission, result.Error.Message);
        Assert.Equal(0, await db.Roles.CountAsync());
        Assert.All((await service.GetTemplatesAsync(default)).Value!.Roles, role => Assert.False(role.IsCustomized));
    }

    [Fact]
    public async Task AnUnknownRole_IsNotFound()
    {
        using var db = NewDatabase();
        var project = NewProject();
        var request = As(db, project, Admin, [ProjectPermissions.ManageAll]);

        Assert.Equal("not_found", (await request.Service.SetTemplateAsync("Tester", new SetRoleTemplateRequest([]), default)).Error.Code);
        Assert.Equal("not_found", (await request.Service.SetOverridesAsync(project.Id, "Tester", new SetRoleOverridesRequest([]), default)).Error.Code);
    }

    [Fact]
    public async Task APermissionAModuleNoLongerDeclares_GrantsNothing_EvenIfItWasStoredInATemplate()
    {
        using var db = NewDatabase();
        var project = NewProject();
        await As(db, project, Admin).Service.SetTemplateAsync(ProjectRoleKeys.Member, new SetRoleTemplateRequest([RisksView, RisksEdit]), default);

        var withoutEdit = new Catalog(
            new PermissionDefinition(RisksView, "RiskManagement", "مشاهده فهرست ریسک‌ها", PermissionScope.Project));

        Assert.Equal([RisksView], await HeldAsync(As(db, project, TeamMember, catalog: withoutEdit), project));
    }

    // ---------------------------------------------------------------- one project's differences

    [Fact]
    public async Task AProjectCanWithholdWhatTheTemplateGives_AndOtherProjectsAreUnaffected()
    {
        using var db = NewDatabase();
        var project = NewProject();
        var other = NewProject();

        var changed = await As(db, project, Manager).Service.SetOverridesAsync(
            project.Id, ProjectRoleKeys.Manager, new SetRoleOverridesRequest([new RoleOverrideCell(RisksEdit, false)]), default);

        Assert.True(changed.IsSuccess);
        Assert.Equal(1, changed.Value!.OverrideCount);
        var held = await HeldAsync(As(db, project, Manager), project);
        Assert.DoesNotContain(RisksEdit, held);
        Assert.Contains(RisksView, held);
        Assert.Contains(RisksEdit, await HeldAsync(As(db, other, Manager), other));
    }

    [Fact]
    public async Task AProjectCanGrantWhatTheTemplateLacks()
    {
        using var db = NewDatabase();
        var project = NewProject();

        await As(db, project, Owner).Service.SetOverridesAsync(
            project.Id, ProjectRoleKeys.Member, new SetRoleOverridesRequest([new RoleOverrideCell(RisksEdit, true)]), default);

        Assert.Contains(RisksEdit, await HeldAsync(As(db, project, TeamMember), project));
    }

    [Fact]
    public async Task APersonWithTwoRoles_HoldsWhatEitherRoleHolds()
    {
        using var db = NewDatabase();
        var project = NewProject();
        // The manager is also on the team: the manager role is denied editing risks here, the member role is given it.
        await As(db, project, Owner).Service.SetOverridesAsync(
            project.Id, ProjectRoleKeys.Manager, new SetRoleOverridesRequest([new RoleOverrideCell(RisksEdit, false)]), default);
        await As(db, project, Owner).Service.SetOverridesAsync(
            project.Id, ProjectRoleKeys.Member, new SetRoleOverridesRequest([new RoleOverrideCell(RisksEdit, true)]), default);

        Assert.Contains(RisksEdit, await HeldAsync(As(db, project, Manager, teamMembers: [Manager]), project));
        Assert.DoesNotContain(RisksEdit, await HeldAsync(As(db, project, Manager, teamMembers: []), project));
    }

    [Fact]
    public async Task AnAdministrator_IsNotLimitedByAProjectsDifferences()
    {
        using var db = NewDatabase();
        var project = NewProject();
        await As(db, project, Owner).Service.SetOverridesAsync(
            project.Id, ProjectRoleKeys.Owner, new SetRoleOverridesRequest([new RoleOverrideCell(RisksEdit, false), new RoleOverrideCell(ProjectAccessPermissions.ManageProject, false)]), default);

        var admin = As(db, project, Admin, [ProjectPermissions.ManageAll]);

        Assert.Contains(RisksEdit, await HeldAsync(admin, project));
        Assert.True((await admin.Service.ResetOverridesAsync(project.Id, null, default)).IsSuccess);
    }

    [Fact]
    public async Task OnlyRealDifferencesAreStored_AndTheLastCellForAPermissionWins()
    {
        using var db = NewDatabase();
        var project = NewProject();
        var service = As(db, project, Manager).Service;

        // Equal to the default: nothing to store.
        var same = await service.SetOverridesAsync(project.Id, ProjectRoleKeys.Manager, new SetRoleOverridesRequest([new RoleOverrideCell(RisksEdit, true)]), default);
        Assert.Equal(0, same.Value!.OverrideCount);
        Assert.Equal(0, await db.Overrides.CountAsync());

        var twice = await service.SetOverridesAsync(project.Id, ProjectRoleKeys.Manager,
            new SetRoleOverridesRequest([new RoleOverrideCell(RisksEdit, true), new RoleOverrideCell(RisksEdit, false)]), default);
        Assert.Equal(1, twice.Value!.OverrideCount);

        // A new request replaces them all; listing none goes back to the default.
        var cleared = await As(db, project, Manager).Service.SetOverridesAsync(project.Id, ProjectRoleKeys.Manager, new SetRoleOverridesRequest([]), default);
        Assert.Equal(0, cleared.Value!.OverrideCount);
        Assert.Equal(0, await db.Overrides.CountAsync());
    }

    [Fact]
    public async Task AnOverrideOfAGlobalPermission_IsRefused()
    {
        using var db = NewDatabase();
        var project = NewProject();

        var result = await As(db, project, Manager).Service.SetOverridesAsync(
            project.Id, ProjectRoleKeys.Manager, new SetRoleOverridesRequest([new RoleOverrideCell(GlobalPermission, true)]), default);

        Assert.Equal("validation.error", result.Error.Code);
        Assert.Equal(0, await db.Overrides.CountAsync());
    }

    [Fact]
    public async Task TheMatrix_ShowsEachRolesCells_AndWhereTheProjectDiffers()
    {
        using var db = NewDatabase();
        var project = NewProject();
        await As(db, project, Manager).Service.SetOverridesAsync(
            project.Id, ProjectRoleKeys.Manager, new SetRoleOverridesRequest([new RoleOverrideCell(TeamManage, false)]), default);

        var matrix = (await As(db, project, TeamMember).Service.GetProjectAsync(project.Id, default)).Value!;

        Assert.Equal(ProjectRoleKeys.All, matrix.Roles.Select(role => role.Key));
        var manager = matrix.Roles.Single(role => role.Key == ProjectRoleKeys.Manager);
        var cell = manager.Permissions.Single(permission => permission.Name == TeamManage);
        Assert.Equal((false, true, true), (cell.Granted, cell.TemplateGranted, cell.Overridden));
        Assert.Equal(1, manager.OverrideCount);
        Assert.Equal(0, matrix.Roles.Single(role => role.Key == ProjectRoleKeys.Owner).OverrideCount);
    }

    [Fact]
    public async Task ResettingOneRoleKeepsTheOthersDifferences_AndResettingAllClearsThem()
    {
        using var db = NewDatabase();
        var project = NewProject();
        var service = As(db, project, Manager).Service;
        await service.SetOverridesAsync(project.Id, ProjectRoleKeys.Manager, new SetRoleOverridesRequest([new RoleOverrideCell(RisksEdit, false)]), default);
        await service.SetOverridesAsync(project.Id, ProjectRoleKeys.Member, new SetRoleOverridesRequest([new RoleOverrideCell(RisksEdit, true)]), default);

        Assert.True((await service.ResetOverridesAsync(project.Id, ProjectRoleKeys.Manager, default)).IsSuccess);
        Assert.Equal(1, await db.Overrides.CountAsync());
        Assert.True((await As(db, project, Manager).Service.ResetOverridesAsync(project.Id, null, default)).IsSuccess);
        Assert.Equal(0, await db.Overrides.CountAsync());
    }

    // ---------------------------------------------------------------- who may change or see it

    [Fact]
    public async Task AMemberMayLookButNotChange_AndAnOutsiderMayDoNeither()
    {
        using var db = NewDatabase();
        var project = NewProject();
        var cells = new SetRoleOverridesRequest([new RoleOverrideCell(RisksEdit, false)]);

        var member = As(db, project, TeamMember);
        Assert.True((await member.Service.GetProjectAsync(project.Id, default)).IsSuccess);
        Assert.Equal("forbidden", (await member.Service.SetOverridesAsync(project.Id, ProjectRoleKeys.Manager, cells, default)).Error.Code);
        Assert.Equal("forbidden", (await member.Service.ResetOverridesAsync(project.Id, null, default)).Error.Code);

        var outsider = As(db, project, Outsider);
        Assert.Equal("forbidden", (await outsider.Service.GetProjectAsync(project.Id, default)).Error.Code);
        Assert.Equal(0, await db.Overrides.CountAsync());
    }

    [Fact]
    public async Task AProjectOfAnotherTenant_IsNotFound()
    {
        using var db = NewDatabase();
        var project = NewProject(Guid.NewGuid());

        var request = As(db, project, Admin, [ProjectPermissions.ManageAll]);

        Assert.Equal("not_found", (await request.Service.GetProjectAsync(project.Id, default)).Error.Code);
        Assert.Equal("not_found", (await request.Service.GetMyPermissionsAsync(project.Id, default)).Error.Code);
        Assert.Equal("not_found", (await request.Service.SetOverridesAsync(project.Id, ProjectRoleKeys.Member, new SetRoleOverridesRequest([]), default)).Error.Code);
    }

    [Fact]
    public async Task MyPermissions_ListsWhatTheCallerHoldsInTheProject()
    {
        using var db = NewDatabase();
        var project = NewProject();

        var mine = (await As(db, project, TeamMember).Service.GetMyPermissionsAsync(project.Id, default)).Value!;

        Assert.Equal([ProjectAccessPermissions.View, RisksView], mine);
    }

    [Fact]
    public async Task WhenAProjectIsDeleted_ItsDifferencesGoWithIt_AndNothingBlocksTheDelete()
    {
        using var db = NewDatabase();
        var project = NewProject();
        await As(db, project, Manager).Service.SetOverridesAsync(project.Id, ProjectRoleKeys.Member, new SetRoleOverridesRequest([new RoleOverrideCell(RisksEdit, true)]), default);
        var participant = new ProjectAccessProjectDeletionParticipant(new ProjectAccessRepository(db));

        Assert.Null(await participant.GetBlockingReasonAsync(Tenant, project.Id, default));
        await participant.OnProjectDeletedAsync(Tenant, project.Id, default);

        Assert.Equal(0, await db.Overrides.CountAsync());
    }

    // ---------------------------------------------------------------- the defaults, the catalogue and the switch

    [Fact]
    public void TheDefaults_AreWhatTheDocumentationSays()
    {
        var scoped = new ProjectScopedPermissions([Declared]);

        Assert.Equal(scoped.Names.Order(), scoped.DefaultsFor(ProjectRoleKeys.Owner).Order());
        Assert.Equal(scoped.Names.Order(), scoped.DefaultsFor(ProjectRoleKeys.Manager).Order());
        Assert.Equal(new[] { ProjectAccessPermissions.View, RisksView }.Order(), scoped.DefaultsFor(ProjectRoleKeys.Member).Order());
        Assert.Empty(scoped.DefaultsFor("Tester"));
        Assert.DoesNotContain(GlobalPermission, scoped.Names);
        Assert.DoesNotContain(ProjectAccessPermissions.ManageTemplates, scoped.Names);
    }

    [Fact]
    public void TheModulesOwnPermissions_AreDeclaredWithTheScopeTheyAreDecidedAt()
    {
        var scopes = new PermissionScopeMap([new ProjectAccessPermissionCatalog()]);

        Assert.Equal(PermissionScope.Global, scopes.Of(ProjectAccessPermissions.ManageTemplates));
        Assert.Equal(PermissionScope.Project, scopes.Of(ProjectAccessPermissions.ManageProject));
        Assert.Equal(PermissionScope.Project, scopes.Of(ProjectAccessPermissions.View));
        Assert.Matches("[؀-ۿ]", ProjectAccessPermissions.All[0].Description);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("false", false)]
    [InlineData("true", true)]
    public void TheModuleIsRegisteredOnlyWhenTheFeatureIsSwitchedOn(string? setting, bool registered)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(setting is null ? [] : new Dictionary<string, string?> { ["Features:ProjectAccess:Enabled"] = setting })
            .Build();

        var services = new ServiceCollection();
        services.AddProjectAccess(configuration);
        services.AddProjectAccessInfrastructure(configuration);

        Assert.Equal(registered, services.Any(d => d.ServiceType == typeof(IScopedPermissionDecider)));
        Assert.Equal(registered, services.Any(d => d.ServiceType == typeof(IPermissionCatalog)));
        Assert.Equal(registered, services.Any(d => d.ServiceType == typeof(IProjectAccessRepository)));
        Assert.Equal(registered, services.Any(d => d.ServiceType == typeof(ProjectAccessDbContext)));
    }

    // ---------------------------------------------------------------- the responsible for an item

    private const string Report = "Progress.Report";

    private static readonly IPermissionCatalog WithItemPermission = new Catalog(
        new PermissionDefinition(RisksView, "RiskManagement", "مشاهده", PermissionScope.Project),
        new PermissionDefinition(RisksEdit, "RiskManagement", "ویرایش", PermissionScope.Project),
        new PermissionDefinition(Report, "WaterfallPlanning", "ثبت پیشرفت", PermissionScope.Project, AppliesToItemResponsible: true),
        new PermissionDefinition(ProjectAccessPermissions.ManageProject, "ProjectAccess", "تعیین", PermissionScope.Project));

    private static readonly Guid Another = Guid.NewGuid();

    [Fact]
    public async Task WhoIsResponsibleForAnItem_HoldsTheResponsibleRolesPermissionsThere_AndOnlyThere()
    {
        using var db = NewDatabase();
        var project = NewProject();
        var member = As(db, project, TeamMember, catalog: WithItemPermission).Resolver;

        Assert.False(await member.HasAsync(project.Id, Report, default));
        Assert.True(await member.HasAsync(project.Id, Report, new ScopedItem(TeamMember), default));
        Assert.False(await member.HasAsync(project.Id, Report, new ScopedItem(Another), default));
        Assert.False(await member.HasAsync(project.Id, Report, new ScopedItem(null), default));
        // It is the item's, not the project's: nothing is added to what the person holds in the project.
        Assert.DoesNotContain(Report, await member.ListAsync(project.Id, default));
    }

    [Fact]
    public async Task NamedResponsibleButNotOnTheProject_HoldsNothingInTheItem()
    {
        using var db = NewDatabase();
        var project = NewProject();
        var stranger = As(db, project, Another, catalog: WithItemPermission).Resolver;

        Assert.False(await stranger.HasAsync(project.Id, Report, new ScopedItem(Another), default));
    }

    [Fact]
    public async Task TheResponsibleRoleHasCellsOnlyForPermissionsThatApplyToIt()
    {
        using var db = NewDatabase();
        var project = NewProject();
        var admin = As(db, project, Admin, [ProjectPermissions.ManageAll], catalog: WithItemPermission).Service;

        var templates = (await admin.GetTemplatesAsync(default)).Value!;
        var matrix = (await admin.GetProjectAsync(project.Id, default)).Value!;
        var refused = await admin.SetTemplateAsync(ProjectRoleKeys.Responsible, new SetRoleTemplateRequest([Report, RisksEdit]), default);

        Assert.Equal([Report], templates.Roles.Single(r => r.Key == ProjectRoleKeys.Responsible).PermissionNames);
        Assert.Equal([Report], matrix.Roles.Single(r => r.Key == ProjectRoleKeys.Responsible).Permissions.Select(c => c.Name));
        Assert.True(templates.Permissions.Single(p => p.Name == Report).AppliesToResponsible);
        Assert.False(templates.Permissions.Single(p => p.Name == RisksEdit).AppliesToResponsible);
        Assert.False(refused.IsSuccess);
        Assert.Contains(RisksEdit, refused.Error.Message);
    }

    [Fact]
    public async Task AProjectCanTakeTheResponsiblePersonsRightAway_OrGiveItWhereTheTemplateDoesNot()
    {
        using var db = NewDatabase();
        var project = NewProject();
        var admin = As(db, project, Admin, [ProjectPermissions.ManageAll], catalog: WithItemPermission).Service;

        Assert.True((await admin.SetOverridesAsync(project.Id, ProjectRoleKeys.Responsible, new SetRoleOverridesRequest([new RoleOverrideCell(Report, false)]), default)).IsSuccess);
        Assert.False(await As(db, project, TeamMember, catalog: WithItemPermission).Resolver.HasAsync(project.Id, Report, new ScopedItem(TeamMember), default));

        Assert.True((await admin.ResetOverridesAsync(project.Id, ProjectRoleKeys.Responsible, default)).IsSuccess);
        Assert.True(await As(db, project, TeamMember, catalog: WithItemPermission).Resolver.HasAsync(project.Id, Report, new ScopedItem(TeamMember), default));

        // The tenant's own template, once edited, rules for projects that do not differ.
        Assert.True((await admin.SetTemplateAsync(ProjectRoleKeys.Responsible, new SetRoleTemplateRequest([]), default)).IsSuccess);
        Assert.False(await As(db, project, TeamMember, catalog: WithItemPermission).Resolver.HasAsync(project.Id, Report, new ScopedItem(TeamMember), default));
    }

    [Fact]
    public async Task TheResponsibleRole_NeverReachesAnotherTenantsProject_OrAnUnknownOne()
    {
        using var db = NewDatabase();
        var project = NewProject();
        var otherTenant = As(db, project, TeamMember, tenant: Guid.NewGuid(), catalog: WithItemPermission).Resolver;
        var unknownProject = As(db, project, TeamMember, catalog: WithItemPermission).Resolver;

        Assert.False(await otherTenant.HasAsync(project.Id, Report, new ScopedItem(TeamMember), default));
        Assert.False(await unknownProject.HasAsync(Guid.NewGuid(), Report, new ScopedItem(TeamMember), default));
    }
}
