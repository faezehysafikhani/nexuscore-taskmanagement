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
/// A real host (test server, real JWT sign-in, the real authorization pipeline) composing the project-management modules a Risk
/// request passes through, over in-memory stores. <see cref="ProjectAccessEnabled"/> is the only difference between the two hosts below.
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
        builder.Services.AddProjectAccess(configuration);
        builder.Services.AddProjectAccessInfrastructure(configuration);

        UseInMemory<NexusCoreDbContext>(builder.Services);
        UseInMemory<ProjectManagementCoreDbContext>(builder.Services);
        UseInMemory<TeamDbContext>(builder.Services);
        UseInMemory<RiskManagementDbContext>(builder.Services);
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
/// Project roles over HTTP, through the real policies, JWT and services: a person's access in a project comes from their role in
/// it (owner, manager, team member), changed by the tenant's template and the project's own differences - not from claims.
/// </summary>
public sealed class ProjectRolesHttpTests(ProjectRolesEnabledHost host) : IClassFixture<ProjectRolesEnabledHost>
{
    private const string Risks = "/api/project-management/risks";
    private const string Access = "/api/project-management/access";

    private sealed record Scene(Guid ProjectId, PmCaller Owner, PmCaller Manager, PmCaller Member, PmCaller Outsider);

    /// <summary>A project with an owner, a manager and a team member, and a person with no part in it - none holding any organization-wide permission.</summary>
    private async Task<Scene> SceneAsync(Guid? tenant = null)
    {
        var tenantId = tenant ?? host.Tenant;
        var owner = await host.UserAsync(tenantId);
        var manager = await host.UserAsync(tenantId);
        var member = await host.UserAsync(tenantId);
        var outsider = await host.UserAsync(tenantId);
        var projectId = await host.ProjectAsync(tenantId, manager.Id, owner.Id, member.Id);
        return new Scene(projectId, owner, manager, member, outsider);
    }

    private static object NewRisk(Guid tenant, Guid project, string description = "Supplier delay") =>
        new { tenantId = tenant, projectId = project, description, probabilityScore = 3, severityScore = 3, impactScore = 3 };

    private async Task<Guid> RiskAsync(PmCaller by, Guid project)
    {
        var created = await host.SendAsync(by, HttpMethod.Post, Risks, NewRisk(by.Tenant, project));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        return (await host.JsonAsync(created)).GetProperty("id").GetGuid();
    }

    private async Task<HttpStatusCode> StatusAsync(PmCaller? caller, HttpMethod method, string path, object? body = null) =>
        (await host.SendAsync(caller, method, path, body)).StatusCode;

    // ---------------------------------------------------------------- access comes from the role, not from claims

    [Fact]
    public async Task AManagerWithNoOrganizationWidePermission_WorksOnTheirProjectsRisks_ThroughTheWholePipeline()
    {
        var s = await SceneAsync();

        var riskId = await RiskAsync(s.Manager, s.ProjectId);

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Manager, HttpMethod.Get, $"{Risks}?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Manager, HttpMethod.Get, $"{Risks}/{riskId}"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Manager, HttpMethod.Get, $"{Risks}/matrix?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Manager, HttpMethod.Put, $"{Risks}/{riskId}",
            new { description = "Changed", probabilityScore = 2, severityScore = 2, impactScore = 2 }));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Manager, HttpMethod.Post, $"{Risks}/{riskId}/submit-for-approval"));
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(s.Manager, HttpMethod.Delete, $"{Risks}/{riskId}"));
    }

    [Fact]
    public async Task TheOwnerHoldsWhatTheManagerDoes()
    {
        var s = await SceneAsync();

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Owner, HttpMethod.Post, Risks, NewRisk(s.Owner.Tenant, s.ProjectId)));
    }

    [Fact]
    public async Task ATeamMemberMayLookByDefault_ButNotChange()
    {
        var s = await SceneAsync();
        var riskId = await RiskAsync(s.Manager, s.ProjectId);

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Member, HttpMethod.Get, $"{Risks}?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Member, HttpMethod.Get, $"{Risks}/{riskId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Post, Risks, NewRisk(s.Member.Tenant, s.ProjectId)));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Put, $"{Risks}/{riskId}",
            new { description = "Changed", probabilityScore = 2, severityScore = 2, impactScore = 2 }));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Post, $"{Risks}/{riskId}/submit-for-approval"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Delete, $"{Risks}/{riskId}"));
    }

    [Fact]
    public async Task APersonWithNoRoleInTheProject_IsRefusedEverywhere()
    {
        var s = await SceneAsync();
        var riskId = await RiskAsync(s.Manager, s.ProjectId);

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Get, $"{Risks}?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Get, $"{Risks}/{riskId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Get, $"{Risks}/matrix?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Get, $"{Risks}/settings?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Get, $"{Risks}/response-submissions?riskId={riskId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Post, Risks, NewRisk(s.Outsider.Tenant, s.ProjectId)));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Put, $"{Risks}/settings",
            new { tenantId = s.Outsider.Tenant, projectId = s.ProjectId }));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Post, $"{Risks}/analyze?projectId={s.ProjectId}&projectContext=x"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Delete, $"{Risks}/{riskId}"));
    }

    [Fact]
    public async Task AnOrganizationWideGrantOfARiskPermission_NoLongerOpensAProjectsRisks()
    {
        var s = await SceneAsync();
        var riskId = await RiskAsync(s.Manager, s.ProjectId);
        var claimOnly = await host.UserAsync(null, RiskPermissions.View, RiskPermissions.Create, RiskPermissions.Edit, RiskPermissions.Delete);

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(claimOnly, HttpMethod.Get, $"{Risks}/{riskId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(claimOnly, HttpMethod.Post, Risks, NewRisk(claimOnly.Tenant, s.ProjectId)));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(claimOnly, HttpMethod.Delete, $"{Risks}/{riskId}"));
    }

    [Fact]
    public async Task AnAdministratorWithManageAll_IsNotLimitedByRoles()
    {
        var s = await SceneAsync();
        var admin = await host.UserAsync(null, ProjectPermissions.ManageAll);

        var riskId = await RiskAsync(admin, s.ProjectId);

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(admin, HttpMethod.Get, $"{Risks}/{riskId}"));
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(admin, HttpMethod.Delete, $"{Risks}/{riskId}"));
    }

    [Fact]
    public async Task APersonOfAnotherOrganization_IsRefused_EvenWithManageAll()
    {
        var s = await SceneAsync();
        var otherTenant = await host.NewTenantAsync();
        var foreignAdmin = await host.UserAsync(otherTenant, ProjectPermissions.ManageAll);

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(foreignAdmin, HttpMethod.Get, $"{Risks}?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(foreignAdmin, HttpMethod.Post, Risks, NewRisk(otherTenant, s.ProjectId)));
    }

    [Fact]
    public async Task ARiskCannotBeCreatedInAProjectThatDoesNotExist()
    {
        var anyone = await host.UserAsync();
        var admin = await host.UserAsync(null, ProjectPermissions.ManageAll);
        var nowhere = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(anyone, HttpMethod.Post, Risks, NewRisk(anyone.Tenant, nowhere)));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(admin, HttpMethod.Post, Risks, NewRisk(admin.Tenant, nowhere)));
    }

    [Fact]
    public async Task AnUnauthenticatedRequest_IsRefusedBeforeAnyProjectIsLookedAt()
    {
        var s = await SceneAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(null, HttpMethod.Get, $"{Risks}?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(null, HttpMethod.Get, $"{Access}/projects/{s.ProjectId}"));
    }

    // ---------------------------------------------------------------- lists that span projects

    [Fact]
    public async Task AListAcrossProjects_HoldsOnlyWhatThePersonMayView()
    {
        var s = await SceneAsync();
        var elsewhere = await host.UserAsync();
        var otherProject = await host.ProjectAsync(host.Tenant, elsewhere.Id, elsewhere.Id);
        var mine = await RiskAsync(s.Manager, s.ProjectId);
        await RiskAsync(elsewhere, otherProject);

        var response = await host.SendAsync(s.Manager, HttpMethod.Post, $"{Risks}/for-projects", new { projectIds = new[] { s.ProjectId, otherProject } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var risks = (await host.JsonAsync(response)).EnumerateArray().ToList();
        Assert.Equal([mine], risks.Select(risk => risk.GetProperty("id").GetGuid()));
    }

    // ---------------------------------------------------------------- the analyze route has no service of its own

    [Fact]
    public async Task TheAnalyzeRoute_AsksThePermissionToo_BeforeAnythingElse()
    {
        var s = await SceneAsync();
        var path = $"{Risks}/analyze?projectId={s.ProjectId}&projectContext=x";

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Post, path));
        // Allowed, so it reaches the missing analyzer: "not configured", not a refusal.
        Assert.Equal(HttpStatusCode.NotImplemented, await StatusAsync(s.Manager, HttpMethod.Post, path));
    }

    // ---------------------------------------------------------------- one project's differences

    [Fact]
    public async Task AProjectCanWithholdAPermissionFromARole_AndOnlyThatProjectIsAffected()
    {
        var s = await SceneAsync();
        var other = await host.ProjectAsync(host.Tenant, s.Manager.Id, s.Owner.Id);
        var riskHere = await RiskAsync(s.Manager, s.ProjectId);
        var riskThere = await RiskAsync(s.Manager, other);

        var changed = await host.SendAsync(s.Manager, HttpMethod.Put, $"{Access}/projects/{s.ProjectId}/roles/Manager/overrides",
            new { cells = new[] { new { permissionName = RiskPermissions.Delete, granted = false } } });

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(1, (await host.JsonAsync(changed)).GetProperty("overrideCount").GetInt32());
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Manager, HttpMethod.Delete, $"{Risks}/{riskHere}"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Manager, HttpMethod.Get, $"{Risks}/{riskHere}"));
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(s.Manager, HttpMethod.Delete, $"{Risks}/{riskThere}"));
    }

    [Fact]
    public async Task APermissionCanBeGivenToARole_AndTakenBackToTheDefault()
    {
        var s = await SceneAsync();
        var create = NewRisk(s.Member.Tenant, s.ProjectId);
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Post, Risks, create));

        await host.SendAsync(s.Owner, HttpMethod.Put, $"{Access}/projects/{s.ProjectId}/roles/Member/overrides",
            new { cells = new[] { new { permissionName = RiskPermissions.Create, granted = true } } });
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Member, HttpMethod.Post, Risks, create));

        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(s.Owner, HttpMethod.Delete, $"{Access}/projects/{s.ProjectId}/overrides"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Post, Risks, create));
    }

    // ---------------------------------------------------------------- the tenant's template

    [Fact]
    public async Task EditingTheTemplate_ChangesWhatARoleMayDoInEveryProjectOfTheOrganization()
    {
        var tenant = await host.NewTenantAsync();
        var s = await SceneAsync(tenant);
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
        var s = await SceneAsync();

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Manager, HttpMethod.Get, $"{Access}/templates"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Manager, HttpMethod.Put, $"{Access}/templates/Member", new { permissionNames = Array.Empty<string>() }));

        var admin = await host.UserAsync(null, ProjectAccessPermissions.ManageTemplates);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(admin, HttpMethod.Get, $"{Access}/templates"));
    }

    // ---------------------------------------------------------------- who may see and change a project's matrix

    [Fact]
    public async Task AMemberMayLookAtTheMatrix_ButNotChangeIt_AndAnOutsiderMayDoNeither()
    {
        var s = await SceneAsync();
        var cells = new { cells = new[] { new { permissionName = RiskPermissions.Delete, granted = false } } };

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Member, HttpMethod.Get, $"{Access}/projects/{s.ProjectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Put, $"{Access}/projects/{s.ProjectId}/roles/Manager/overrides", cells));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, HttpMethod.Delete, $"{Access}/projects/{s.ProjectId}/overrides"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Get, $"{Access}/projects/{s.ProjectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Put, $"{Access}/projects/{s.ProjectId}/roles/Manager/overrides", cells));
    }

    [Fact]
    public async Task AUnknownRoleOrProject_IsNotFound()
    {
        var s = await SceneAsync();

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(s.Owner, HttpMethod.Put, $"{Access}/projects/{s.ProjectId}/roles/Tester/overrides", new { cells = Array.Empty<object>() }));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(s.Owner, HttpMethod.Get, $"{Access}/projects/{Guid.NewGuid()}"));
    }

    [Fact]
    public async Task MyPermissions_ListsWhatTheCallerHoldsInTheProject()
    {
        var s = await SceneAsync();

        var mine = (await host.JsonAsync(await host.SendAsync(s.Member, HttpMethod.Get, $"{Access}/projects/{s.ProjectId}/me"))).EnumerateArray()
            .Select(permission => permission.GetString()).ToList();

        Assert.Contains(RiskPermissions.View, mine);
        Assert.DoesNotContain(RiskPermissions.Create, mine);
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, HttpMethod.Get, $"{Risks}?projectId={s.ProjectId}"));
        Assert.Empty((await host.JsonAsync(await host.SendAsync(s.Outsider, HttpMethod.Get, $"{Access}/projects/{s.ProjectId}/me"))).EnumerateArray());
    }
}

/// <summary>
/// The same host without project roles: nothing changes. Risk is guarded by the organization-wide permissions, and none of the
/// project-roles routes exist.
/// </summary>
public sealed class ProjectRolesDisabledHttpTests(ProjectRolesDisabledHost host) : IClassFixture<ProjectRolesDisabledHost>
{
    private const string Risks = "/api/project-management/risks";

    private async Task<HttpStatusCode> StatusAsync(PmCaller? caller, HttpMethod method, string path, object? body = null) =>
        (await host.SendAsync(caller, method, path, body)).StatusCode;

    [Fact]
    public async Task RiskIsGuardedByTheUsersOwnPermissions_AsItAlwaysWas()
    {
        var manager = await host.UserAsync();
        var projectId = await host.ProjectAsync(host.Tenant, manager.Id, manager.Id);
        var holder = await host.UserAsync(null, RiskPermissions.View, RiskPermissions.Create);
        var body = new { tenantId = host.Tenant, projectId, description = "Supplier delay", probabilityScore = 3, severityScore = 3, impactScore = 3 };

        // Holding the permission is enough, whatever one's part in the project; the project's manager without it is refused.
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(holder, HttpMethod.Post, Risks, body));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(holder, HttpMethod.Get, $"{Risks}?projectId={projectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(manager, HttpMethod.Post, Risks, body));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(manager, HttpMethod.Get, $"{Risks}?projectId={projectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(holder, HttpMethod.Delete, $"{Risks}/{Guid.NewGuid()}"));
    }

    [Fact]
    public async Task TheProjectRolesRoutes_DoNotExist()
    {
        var admin = await host.UserAsync(null, ProjectAccessPermissions.ManageTemplates, ProjectPermissions.ManageAll);

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(admin, HttpMethod.Get, "/api/project-management/access/templates"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(admin, HttpMethod.Get, $"/api/project-management/access/projects/{Guid.NewGuid()}"));
    }

    [Fact]
    public async Task TheProjectRolesPermissions_AreNotEvenCatalogued()
    {
        using var scope = host.ServicesForTests.CreateScope();

        var names = scope.ServiceProvider.GetServices<IPermissionCatalog>().SelectMany(c => c.GetPermissions()).Select(p => p.Name).ToList();

        Assert.DoesNotContain(ProjectAccessPermissions.ManageProject, names);
        Assert.Contains(RiskPermissions.View, names);
        await Task.CompletedTask;
    }
}
