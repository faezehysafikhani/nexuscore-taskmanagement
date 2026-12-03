using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Nexus.Integrations.ProjectAccess;
using Nexus.Integrations.ProjectAccess.Endpoints;
using Nexus.Integrations.ProjectAccess.Infrastructure;
using Nexus.Integrations.ProjectAccess.Permissions;
using Nexus.Integrations.ProjectVisibility.Application;
using Nexus.ProjectManagement.Core;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Domain;
using Nexus.ProjectManagement.Core.Infrastructure;
using Nexus.ProjectManagement.Core.Permissions;
using Nexus.ProjectManagement.RiskManagement;
using Nexus.ProjectManagement.RiskManagement.Endpoints;
using Nexus.ProjectManagement.RiskManagement.Infrastructure;
using Nexus.ProjectManagement.RiskManagement.Permissions;
using Nexus.ProjectManagement.StakeholderManagement;
using Nexus.ProjectManagement.StakeholderManagement.Endpoints;
using Nexus.ProjectManagement.StakeholderManagement.Infrastructure;
using Nexus.ProjectManagement.StakeholderManagement.Permissions;
using Nexus.ProjectManagement.Team;
using Nexus.ProjectManagement.Team.Application;
using Nexus.ProjectManagement.Team.Domain;
using Nexus.ProjectManagement.Team.Infrastructure;
using NexusCore.Application;
using NexusCore.Application.Identity.Permissions;
using NexusCore.Application.Security;
using NexusCore.Domain.Identity;
using NexusCore.Infrastructure;
using NexusCore.Infrastructure.Persistence;
using NexusCore.Infrastructure.Security;

namespace Nexus.CompositionTests;

/// <summary>A signed-in test user: the token to present.</summary>
public sealed record PmCaller(Guid Id, Guid Tenant, string Token);

/// <summary>
/// A real host (test server, real JWT sign-in, the real authorization pipeline) composing the project-management modules migrated
/// to per-project permissions (see <see cref="ProjectScopedModules"/>), over in-memory stores. <see cref="ProjectAccessEnabled"/> is the only difference between the two hosts below.
/// </summary>
public abstract class ProjectRolesHost : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private int _serial;

    protected abstract bool ProjectAccessEnabled { get; }

    public Guid Tenant { get; } = Guid.NewGuid();

    public IServiceProvider ServicesForTests => _app.Services;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Features:ProjectAccess:Enabled"] = ProjectAccessEnabled ? "true" : "false",
            ["FileStorage:RootPath"] = Path.Combine(Path.GetTempPath(), $"project-roles-tests-{Guid.NewGuid():N}"),
        });
        var configuration = builder.Configuration;

        builder.Services.AddApplication();
        builder.Services.AddInfrastructure(configuration);

        builder.Services.AddProjectManagementCore();
        builder.Services.AddProjectManagementCoreInfrastructure(configuration);
        builder.Services.AddProjectTeam();
        builder.Services.AddProjectTeamInfrastructure(configuration);
        builder.Services.AddScoped<IProjectMembershipReader, TeamProjectMembershipReader>();
        builder.Services.AddRiskManagement();
        builder.Services.AddRiskManagementInfrastructure(configuration);
        builder.Services.AddStakeholderManagement();
        builder.Services.AddStakeholderManagementInfrastructure(configuration);
        builder.Services.AddProjectAccess(configuration);
        builder.Services.AddProjectAccessInfrastructure(configuration);

        UseInMemory<NexusCoreDbContext>(builder.Services);
        UseInMemory<ProjectManagementCoreDbContext>(builder.Services);
        UseInMemory<TeamDbContext>(builder.Services);
        UseInMemory<RiskManagementDbContext>(builder.Services);
        UseInMemory<StakeholderManagementDbContext>(builder.Services);
        if (ProjectAccessEnabled)
        {
            UseInMemory<ProjectAccessDbContext>(builder.Services);
        }

        var jwt = new JwtOptions();
        builder.Services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true, ValidateAudience = true, ValidateIssuerSigningKey = true, ValidateLifetime = true,
                    ValidIssuer = jwt.Issuer, ValidAudience = jwt.Audience,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
                };
            });
        builder.Services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();
        builder.Services.AddAuthorization();
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapRiskEndpoints();
        _app.MapStakeholderEndpoints();
        if (ProjectAccessEnabled)
        {
            _app.MapProjectAccessEndpoints();
        }

        await _app.StartAsync();
        _client = _app.GetTestClient();
        await SeedAsync();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private static void UseInMemory<TContext>(IServiceCollection services) where TContext : DbContext
    {
        var database = Guid.NewGuid().ToString();
        services.RemoveAll<DbContextOptions<TContext>>();
        services.AddDbContext<TContext>((provider, options) => options
            .UseInMemoryDatabase(database)
            .AddInterceptors(provider.GetRequiredService<AuditingInterceptor>(), provider.GetRequiredService<DomainEventDispatchInterceptor>()));
    }

    private async Task SeedAsync()
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NexusCoreDbContext>();
        db.Tenants.Add(new Tenant(Tenant, "T", "t"));
        foreach (var definition in scope.ServiceProvider.GetServices<IPermissionCatalog>().SelectMany(c => c.GetPermissions()).DistinctBy(d => d.Name))
        {
            db.Permissions.Add(new Permission(Guid.NewGuid(), definition.Name, definition.Module, definition.Description));
        }

        await db.SaveChangesAsync();
    }

    /// <summary>Another organization, for a test that must not touch this one's templates.</summary>
    public async Task<Guid> NewTenantAsync()
    {
        using var scope = _app.Services.CreateScope();
        var tenantId = Guid.NewGuid();
        var serial = Interlocked.Increment(ref _serial);
        scope.ServiceProvider.GetRequiredService<NexusCoreDbContext>().Tenants.Add(new Tenant(tenantId, $"T{serial}", $"t{serial}"));
        await scope.ServiceProvider.GetRequiredService<NexusCoreDbContext>().SaveChangesAsync();
        return tenantId;
    }

    /// <summary>A new user holding exactly these organization-wide permissions (direct grants), with a signed token.</summary>
    public async Task<PmCaller> UserAsync(Guid? tenant = null, params string[] permissions)
    {
        var tenantId = tenant ?? Tenant;
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NexusCoreDbContext>();
        var serial = Interlocked.Increment(ref _serial);
        var ids = await db.Permissions.Where(p => permissions.Contains(p.Name)).Select(p => p.Id).ToArrayAsync();

        var user = new User(Guid.NewGuid(), tenantId, null, $"User {serial}", "not-used");
        user.UpdateContactDetails($"00{serial:D8}", null, notifySms: false);
        user.SetDirectPermissions(ids);
        db.Users.Add(user);

        // Every request is checked against the session of its token (sid): a long-lived one for the test.
        var session = new UserSession(Guid.NewGuid(), user.Id, tenantId, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(10), 36000, "test", null, null, null);
        db.UserSessions.Add(session);
        await db.SaveChangesAsync();

        // Signed with no permissions: every request reads the user's current ones.
        var token = scope.ServiceProvider.GetRequiredService<IJwtTokenService>().CreateAccessToken(user, [], session.Id).Token;
        return new PmCaller(user.Id, tenantId, token);
    }

    /// <summary>A project of the tenant with this manager and owner, and these people on its team.</summary>
    public async Task<Guid> ProjectAsync(Guid tenant, Guid manager, Guid owner, params Guid[] team)
    {
        using var scope = _app.Services.CreateScope();
        var project = new Project(Guid.NewGuid(), tenant, "Project", $"P{Interlocked.Increment(ref _serial)}", ProjectType.Waterfall, manager, owner);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        await scope.ServiceProvider.GetRequiredService<IProjectManagementUnitOfWork>().SaveChangesAsync();

        var members = scope.ServiceProvider.GetRequiredService<ITeamRepository>();
        foreach (var person in team)
        {
            await members.AddMemberAsync(new ProjectMember(Guid.NewGuid(), tenant, project.Id, person), default);
        }

        await scope.ServiceProvider.GetRequiredService<ITeamUnitOfWork>().SaveChangesAsync();
        return project.Id;
    }

    public async Task<HttpResponseMessage> SendAsync(PmCaller? caller, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (caller is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", caller.Token);
        }

        request.Content = body is null ? null : JsonContent.Create(body);
        return await _client.SendAsync(request);
    }

    public async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
}

public sealed class ProjectRolesEnabledHost : ProjectRolesHost
{
    protected override bool ProjectAccessEnabled => true;
}

public sealed class ProjectRolesDisabledHost : ProjectRolesHost
{
    protected override bool ProjectAccessEnabled => false;
}

/// <summary>
/// A module whose permissions are decided per project, described by the routes and bodies its REST surface shares with the others:
/// <c>{base}?projectId=</c>, <c>{base}/{id}</c>, <c>/matrix</c>, <c>/settings</c>, <c>/for-projects</c>, <c>/submit-for-approval</c>
/// and <c>/analyze</c>. Migrating another module adds one entry to <see cref="ProjectScopedModules.All"/>.
/// </summary>
public sealed record ProjectScopedModule(
    string Name,
    string BasePath,
    string View,
    string Create,
    string Edit,
    string Delete,
    Func<Guid, Guid, object> NewItem,
    object UpdateItem,
    Func<Guid, Guid, object> Settings)
{
    public override string ToString() => Name;
}

public static class ProjectScopedModules
{
    public static IReadOnlyList<ProjectScopedModule> All { get; } =
    [
        new("Risk", "/api/project-management/risks",
            RiskPermissions.View, RiskPermissions.Create, RiskPermissions.Edit, RiskPermissions.Delete,
            (tenant, project) => new { tenantId = tenant, projectId = project, description = "Supplier delay", probabilityScore = 3, severityScore = 3, impactScore = 3 },
            new { description = "Changed", probabilityScore = 2, severityScore = 2, impactScore = 2 },
            (tenant, project) => new { tenantId = tenant, projectId = project }),
        new("Stakeholder", "/api/project-management/stakeholders",
            StakeholderPermissions.View, StakeholderPermissions.Create, StakeholderPermissions.Edit, StakeholderPermissions.Delete,
            (tenant, project) => new { tenantId = tenant, projectId = project, name = "Supplier", isInternal = false, power = "High", interest = "High" },
            new { name = "Changed", isInternal = false, power = "Low", interest = "Low" },
            (tenant, project) => new { tenantId = tenant, projectId = project, manageClosely = "Meet weekly" }),
    ];

    public static TheoryData<string> Names
    {
        get
        {
            var names = new TheoryData<string>();
            foreach (var module in All)
            {
                names.Add(module.Name);
            }

            return names;
        }
    }

    public static ProjectScopedModule Named(string name) => All.Single(module => module.Name == name);
}

/// <summary>A project with an owner, a manager and a team member, and a person with no part in it - none holding any organization-wide permission.</summary>
public sealed record ProjectRolesScene(Guid ProjectId, PmCaller Owner, PmCaller Manager, PmCaller Member, PmCaller Outsider)
{
    public static async Task<ProjectRolesScene> CreateAsync(ProjectRolesHost host, Guid? tenant = null)
    {
        var tenantId = tenant ?? host.Tenant;
        var owner = await host.UserAsync(tenantId);
        var manager = await host.UserAsync(tenantId);
        var member = await host.UserAsync(tenantId);
        var outsider = await host.UserAsync(tenantId);
        var projectId = await host.ProjectAsync(tenantId, manager.Id, owner.Id, member.Id);
        return new ProjectRolesScene(projectId, owner, manager, member, outsider);
    }
}

/// <summary>
/// Every module decided per project, over HTTP through the real policies, JWT and services: a person's access in a project comes from
/// their role in it (owner, manager, team member), not from organization-wide grants.
/// </summary>
public sealed class ProjectScopedModuleHttpTests(ProjectRolesEnabledHost host) : IClassFixture<ProjectRolesEnabledHost>
{
    public static TheoryData<string> Modules => ProjectScopedModules.Names;

    private async Task<HttpStatusCode> StatusAsync(PmCaller? caller, HttpMethod method, string path, object? body = null) =>
        (await host.SendAsync(caller, method, path, body)).StatusCode;

    private async Task<Guid> ItemAsync(ProjectScopedModule module, PmCaller by, Guid project)
    {
        var created = await host.SendAsync(by, HttpMethod.Post, module.BasePath, module.NewItem(by.Tenant, project));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        return (await host.JsonAsync(created)).GetProperty("id").GetGuid();
    }

    [Fact]
    public void EveryMigratedModule_IsInTheTable()
    {
        // A module that declares its permissions per project must be exercised here: without its service checks every signed-in user would pass.
        using var scope = host.ServicesForTests.CreateScope();
        var declaredModules = scope.ServiceProvider.GetServices<IPermissionCatalog>()
            .SelectMany(catalog => catalog.GetPermissions())
            .Where(permission => permission.Scope == PermissionScope.Project && permission.Module != "ProjectAccess")
            .Select(permission => permission.Name)
            .ToHashSet();
        var tested = ProjectScopedModules.All.SelectMany(module => new[] { module.View, module.Create, module.Edit, module.Delete }).ToHashSet();

        Assert.Empty(declaredModules.Where(name => name.EndsWith(".View") || name.EndsWith(".Create") || name.EndsWith(".Edit") || name.EndsWith(".Delete")).Except(tested));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task AManagerWithNoOrganizationWidePermission_WorksOnTheirProject_ThroughTheWholePipeline(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);

        var id = await ItemAsync(module, s.Manager, s.ProjectId);

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Manager, HttpMethod.Get, $"{module.BasePath}?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Manager, HttpMethod.Get, $"{module.BasePath}/{id}"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Manager, HttpMethod.Get, $"{module.BasePath}/matrix?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Manager, HttpMethod.Get, $"{module.BasePath}/settings?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Manager, HttpMethod.Put, $"{module.BasePath}/settings", module.Settings(s.Manager.Tenant, s.ProjectId)));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Manager, HttpMethod.Put, $"{module.BasePath}/{id}", module.UpdateItem));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Manager, HttpMethod.Post, $"{module.BasePath}/{id}/submit-for-approval"));
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(s.Manager, HttpMethod.Delete, $"{module.BasePath}/{id}"));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task TheOwnerHoldsWhatTheManagerDoes(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Owner, HttpMethod.Post, module.BasePath, module.NewItem(s.Owner.Tenant, s.ProjectId)));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task ATeamMemberMayLookByDefault_ButNotChange(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);
        var id = await ItemAsync(module, s.Manager, s.ProjectId);

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Member, HttpMethod.Get, $"{module.BasePath}?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Member, HttpMethod.Get, $"{module.BasePath}/{id}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Post, module.BasePath, module.NewItem(s.Member.Tenant, s.ProjectId)));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Put, $"{module.BasePath}/{id}", module.UpdateItem));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Put, $"{module.BasePath}/settings", module.Settings(s.Member.Tenant, s.ProjectId)));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Post, $"{module.BasePath}/{id}/submit-for-approval"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Delete, $"{module.BasePath}/{id}"));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task APersonWithNoRoleInTheProject_IsRefusedEverywhere(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);
        var id = await ItemAsync(module, s.Manager, s.ProjectId);

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Get, $"{module.BasePath}?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Get, $"{module.BasePath}/{id}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Get, $"{module.BasePath}/matrix?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Get, $"{module.BasePath}/settings?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Put, $"{module.BasePath}/settings", module.Settings(s.Outsider.Tenant, s.ProjectId)));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Post, module.BasePath, module.NewItem(s.Outsider.Tenant, s.ProjectId)));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Put, $"{module.BasePath}/{id}", module.UpdateItem));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Post, $"{module.BasePath}/{id}/submit-for-approval"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Post, $"{module.BasePath}/analyze?projectId={s.ProjectId}&projectContext=x"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Delete, $"{module.BasePath}/{id}"));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task AnOrganizationWideGrantOfTheModulesPermissions_NoLongerOpensAProject(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);
        var id = await ItemAsync(module, s.Manager, s.ProjectId);
        var claimOnly = await host.UserAsync(null, module.View, module.Create, module.Edit, module.Delete);

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(claimOnly, HttpMethod.Get, $"{module.BasePath}/{id}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(claimOnly, HttpMethod.Post, module.BasePath, module.NewItem(claimOnly.Tenant, s.ProjectId)));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(claimOnly, HttpMethod.Delete, $"{module.BasePath}/{id}"));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task AnAdministratorWithManageAll_IsNotLimitedByRoles(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);
        var admin = await host.UserAsync(null, ProjectPermissions.ManageAll);

        var id = await ItemAsync(module, admin, s.ProjectId);

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(admin, HttpMethod.Get, $"{module.BasePath}/{id}"));
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(admin, HttpMethod.Delete, $"{module.BasePath}/{id}"));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task APersonOfAnotherOrganization_IsRefused_EvenWithManageAll(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);
        var otherTenant = await host.NewTenantAsync();
        var foreignAdmin = await host.UserAsync(otherTenant, ProjectPermissions.ManageAll);

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(foreignAdmin, HttpMethod.Get, $"{module.BasePath}?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(foreignAdmin, HttpMethod.Post, module.BasePath, module.NewItem(otherTenant, s.ProjectId)));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task NothingCanBeCreatedInAProjectThatDoesNotExist(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var anyone = await host.UserAsync();
        var admin = await host.UserAsync(null, ProjectPermissions.ManageAll);
        var nowhere = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(anyone, HttpMethod.Post, module.BasePath, module.NewItem(anyone.Tenant, nowhere)));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(admin, HttpMethod.Post, module.BasePath, module.NewItem(admin.Tenant, nowhere)));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task AListAcrossProjects_HoldsOnlyWhatThePersonMayView(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);
        var elsewhere = await host.UserAsync();
        var otherProject = await host.ProjectAsync(host.Tenant, elsewhere.Id, elsewhere.Id);
        var mine = await ItemAsync(module, s.Manager, s.ProjectId);
        await ItemAsync(module, elsewhere, otherProject);

        var response = await host.SendAsync(s.Manager, HttpMethod.Post, $"{module.BasePath}/for-projects", new { projectIds = new[] { s.ProjectId, otherProject } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([mine], (await host.JsonAsync(response)).EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task TheAnalyzeRoute_AsksThePermissionToo_BeforeAnythingElse(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);
        var path = $"{module.BasePath}/analyze?projectId={s.ProjectId}&projectContext=x";

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Post, path));
        // Allowed, so it reaches the missing analyzer: "not configured", not a refusal.
        Assert.Equal(HttpStatusCode.NotImplemented, await StatusAsync(s.Manager, HttpMethod.Post, path));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task AProjectCanWithholdTheModulesDeletePermission_AndOnlyThatProjectIsAffected(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);
        var other = await host.ProjectAsync(host.Tenant, s.Manager.Id, s.Owner.Id);
        var here = await ItemAsync(module, s.Manager, s.ProjectId);
        var there = await ItemAsync(module, s.Manager, other);

        var changed = await host.SendAsync(s.Manager, HttpMethod.Put, $"/api/project-management/access/projects/{s.ProjectId}/roles/Manager/overrides",
            new { cells = new[] { new { permissionName = module.Delete, granted = false } } });

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Manager, HttpMethod.Delete, $"{module.BasePath}/{here}"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Manager, HttpMethod.Get, $"{module.BasePath}/{here}"));
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(s.Manager, HttpMethod.Delete, $"{module.BasePath}/{there}"));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task AnUnauthenticatedRequest_IsRefused(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(null, HttpMethod.Get, $"{module.BasePath}?projectId={s.ProjectId}"));
    }
}

/// <summary>
/// The project-roles API over HTTP: the tenant's templates, a project's differences and who may see or change them. Risk stands in
/// for any module decided per project.
/// </summary>
public sealed class ProjectRolesHttpTests(ProjectRolesEnabledHost host) : IClassFixture<ProjectRolesEnabledHost>
{
    private const string Risks = "/api/project-management/risks";
    private const string Access = "/api/project-management/access";

    private static object NewRisk(Guid tenant, Guid project) =>
        new { tenantId = tenant, projectId = project, description = "Supplier delay", probabilityScore = 3, severityScore = 3, impactScore = 3 };

    private async Task<HttpStatusCode> StatusAsync(PmCaller? caller, HttpMethod method, string path, object? body = null) =>
        (await host.SendAsync(caller, method, path, body)).StatusCode;

    [Fact]
    public async Task ARisksResponseReports_AreGuardedByTheProjectToo()
    {
        var s = await ProjectRolesScene.CreateAsync(host);
        var created = await host.SendAsync(s.Manager, HttpMethod.Post, Risks, NewRisk(s.Manager.Tenant, s.ProjectId));
        var riskId = (await host.JsonAsync(created)).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Member, HttpMethod.Get, $"{Risks}/response-submissions?riskId={riskId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Get, $"{Risks}/response-submissions?riskId={riskId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Post, $"{Risks}/response-submissions",
            new { tenantId = s.Outsider.Tenant, riskId, status = "InProgress" }));
    }

    [Fact]
    public async Task APermissionCanBeGivenToARole_AndTakenBackToTheDefault()
    {
        var s = await ProjectRolesScene.CreateAsync(host);
        var create = NewRisk(s.Member.Tenant, s.ProjectId);
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Post, Risks, create));

        var changed = await host.SendAsync(s.Owner, HttpMethod.Put, $"{Access}/projects/{s.ProjectId}/roles/Member/overrides",
            new { cells = new[] { new { permissionName = RiskPermissions.Create, granted = true } } });
        Assert.Equal(1, (await host.JsonAsync(changed)).GetProperty("overrideCount").GetInt32());
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Member, HttpMethod.Post, Risks, create));

        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(s.Owner, HttpMethod.Delete, $"{Access}/projects/{s.ProjectId}/overrides"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Post, Risks, create));
    }

    [Fact]
    public async Task EditingTheTemplate_ChangesWhatARoleMayDoInEveryProjectOfTheOrganization()
    {
        var tenant = await host.NewTenantAsync();
        var s = await ProjectRolesScene.CreateAsync(host, tenant);
        var admin = await host.UserAsync(tenant, ProjectAccessPermissions.ManageTemplates);
        var create = NewRisk(tenant, s.ProjectId);
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Post, Risks, create));

        var saved = await host.SendAsync(admin, HttpMethod.Put, $"{Access}/templates/Member",
            new { permissionNames = new[] { RiskPermissions.View, RiskPermissions.Create } });

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.True((await host.JsonAsync(saved)).GetProperty("isCustomized").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Member, HttpMethod.Post, Risks, create));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Manager, HttpMethod.Post, Risks, create));
    }

    [Fact]
    public async Task OnlySomeoneHoldingTheTemplatePermission_MayReadOrEditTheTemplate()
    {
        var s = await ProjectRolesScene.CreateAsync(host);

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Manager, HttpMethod.Get, $"{Access}/templates"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Manager, HttpMethod.Put, $"{Access}/templates/Member", new { permissionNames = Array.Empty<string>() }));

        var admin = await host.UserAsync(null, ProjectAccessPermissions.ManageTemplates);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(admin, HttpMethod.Get, $"{Access}/templates"));
    }

    [Fact]
    public async Task AMemberMayLookAtTheMatrix_ButNotChangeIt_AndAnOutsiderMayDoNeither()
    {
        var s = await ProjectRolesScene.CreateAsync(host);
        var cells = new { cells = new[] { new { permissionName = RiskPermissions.Delete, granted = false } } };

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Member, HttpMethod.Get, $"{Access}/projects/{s.ProjectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Put, $"{Access}/projects/{s.ProjectId}/roles/Manager/overrides", cells));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Delete, $"{Access}/projects/{s.ProjectId}/overrides"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Get, $"{Access}/projects/{s.ProjectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Put, $"{Access}/projects/{s.ProjectId}/roles/Manager/overrides", cells));
    }

    [Fact]
    public async Task AnUnknownRoleOrProject_IsNotFound_AndAnUnauthenticatedRequestIsRefused()
    {
        var s = await ProjectRolesScene.CreateAsync(host);

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(s.Owner, HttpMethod.Put, $"{Access}/projects/{s.ProjectId}/roles/Tester/overrides", new { cells = Array.Empty<object>() }));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(s.Owner, HttpMethod.Get, $"{Access}/projects/{Guid.NewGuid()}"));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(null, HttpMethod.Get, $"{Access}/projects/{s.ProjectId}"));
    }

    [Fact]
    public async Task MyPermissions_ListsWhatTheCallerHoldsInTheProject()
    {
        var s = await ProjectRolesScene.CreateAsync(host);

        var mine = (await host.JsonAsync(await host.SendAsync(s.Member, HttpMethod.Get, $"{Access}/projects/{s.ProjectId}/me"))).EnumerateArray()
            .Select(permission => permission.GetString()).ToList();

        Assert.Contains(RiskPermissions.View, mine);
        Assert.Contains(StakeholderPermissions.View, mine);
        Assert.DoesNotContain(RiskPermissions.Create, mine);
        Assert.Empty((await host.JsonAsync(await host.SendAsync(s.Outsider, HttpMethod.Get, $"{Access}/projects/{s.ProjectId}/me"))).EnumerateArray());
    }
}

/// <summary>
/// The same host without project roles: nothing changes. Each module is guarded by the organization-wide permissions, and none of the
/// project-roles routes exist.
/// </summary>
public sealed class ProjectRolesDisabledHttpTests(ProjectRolesDisabledHost host) : IClassFixture<ProjectRolesDisabledHost>
{
    public static TheoryData<string> Modules => ProjectScopedModules.Names;

    private async Task<HttpStatusCode> StatusAsync(PmCaller? caller, HttpMethod method, string path, object? body = null) =>
        (await host.SendAsync(caller, method, path, body)).StatusCode;

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task TheModuleIsGuardedByTheUsersOwnPermissions_AsItAlwaysWas(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var manager = await host.UserAsync();
        var projectId = await host.ProjectAsync(host.Tenant, manager.Id, manager.Id);
        var holder = await host.UserAsync(null, module.View, module.Create);
        var body = module.NewItem(host.Tenant, projectId);

        // Holding the permission is enough, whatever one's part in the project; the project's manager without it is refused.
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(holder, HttpMethod.Post, module.BasePath, body));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(holder, HttpMethod.Get, $"{module.BasePath}?projectId={projectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(manager, HttpMethod.Post, module.BasePath, body));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(manager, HttpMethod.Get, $"{module.BasePath}?projectId={projectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(holder, HttpMethod.Delete, $"{module.BasePath}/{Guid.NewGuid()}"));
    }

    [Fact]
    public async Task TheProjectRolesRoutes_DoNotExist()
    {
        var admin = await host.UserAsync(null, ProjectAccessPermissions.ManageTemplates, ProjectPermissions.ManageAll);

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(admin, HttpMethod.Get, "/api/project-management/access/templates"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(admin, HttpMethod.Get, $"/api/project-management/access/projects/{Guid.NewGuid()}"));
    }

    [Fact]
    public void TheProjectRolesPermissions_AreNotCatalogued_AndNoScopeIsInForce()
    {
        using var scope = host.ServicesForTests.CreateScope();

        var names = scope.ServiceProvider.GetServices<IPermissionCatalog>().SelectMany(c => c.GetPermissions()).Select(p => p.Name).ToList();
        var scopes = scope.ServiceProvider.GetRequiredService<PermissionScopeMap>();

        Assert.DoesNotContain(ProjectAccessPermissions.ManageProject, names);
        Assert.All(ProjectScopedModules.All, module => Assert.Equal(PermissionScope.Global, scopes.Of(module.View)));
    }
}
