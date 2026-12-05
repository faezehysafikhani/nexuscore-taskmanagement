using Nexus.ProjectManagement.Core.Endpoints;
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
using Nexus.ProjectManagement.Agile;
using Nexus.ProjectManagement.Contracts;
using Nexus.ProjectManagement.Contracts.Endpoints;
using Nexus.ProjectManagement.Contracts.Infrastructure;
using Nexus.ProjectManagement.Agile.Endpoints;
using Nexus.ProjectManagement.Agile.Infrastructure;
using Nexus.ProjectManagement.Core;
using Nexus.ProjectManagement.Core.Application;
using Nexus.ProjectManagement.Core.Domain;
using Nexus.ProjectManagement.Core.Infrastructure;
using Nexus.ProjectManagement.Core.Permissions;
using Nexus.ProjectManagement.Deliverables;
using Nexus.ProjectManagement.Deliverables.Application;
using Nexus.ProjectManagement.Deliverables.Domain;
using Nexus.ProjectManagement.Deliverables.Endpoints;
using Nexus.ProjectManagement.Deliverables.Infrastructure;
using Nexus.ProjectManagement.Deliverables.Permissions;
using Nexus.ProjectManagement.Documents;
using Nexus.ProjectManagement.Documents.Endpoints;
using Nexus.ProjectManagement.Documents.Infrastructure;
using Nexus.ProjectManagement.Documents.Permissions;
using Nexus.ProjectManagement.History;
using Nexus.ProjectManagement.History.Endpoints;
using Nexus.ProjectManagement.History.Infrastructure;
using Nexus.ProjectManagement.History.Permissions;
using Nexus.ProjectManagement.Kpi;
using Nexus.ProjectManagement.Progress;
using Nexus.ProjectManagement.Progress.Endpoints;
using Nexus.ProjectManagement.Progress.Infrastructure;
using Nexus.ProjectManagement.Progress.Permissions;
using Nexus.ProjectManagement.Kpi.Endpoints;
using Nexus.ProjectManagement.Kpi.Infrastructure;
using Nexus.ProjectManagement.Kpi.Permissions;
using Nexus.ProjectManagement.RiskManagement;
using Nexus.ProjectManagement.RiskManagement.Endpoints;
using Nexus.ProjectManagement.RiskManagement.Infrastructure;
using Nexus.ProjectManagement.RiskManagement.Permissions;
using Nexus.ProjectManagement.StakeholderManagement;
using Nexus.ProjectManagement.StakeholderManagement.Endpoints;
using Nexus.ProjectManagement.StakeholderManagement.Infrastructure;
using Nexus.ProjectManagement.StakeholderManagement.Permissions;
using Nexus.ProjectManagement.Team;
using Nexus.ProjectManagement.Waterfall;
using Nexus.ProjectManagement.Waterfall.Endpoints;
using Nexus.ProjectManagement.Waterfall.Infrastructure;
using WaterfallActivityPermissions = Nexus.ProjectManagement.Waterfall.Permissions.WaterfallPermissions;
using Nexus.ProjectManagement.Team.Application;
using Nexus.ProjectManagement.Team.Domain;
using Nexus.ProjectManagement.Team.Endpoints;
using Nexus.ProjectManagement.Team.Infrastructure;
using Nexus.ProjectManagement.Team.Permissions;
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

    /// <summary>Every route the host maps.</summary>
    public IReadOnlyList<Microsoft.AspNetCore.Routing.RouteEndpoint> Endpoints() =>
        ((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)_app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .ToList();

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
        // What the portfolio uses to decide who sees a project (team members here); opening one project follows the same rule.
        builder.Services.AddScoped<IVisibilityProvider, TeamMembershipVisibilityProvider>();
        builder.Services.AddRiskManagement();
        builder.Services.AddRiskManagementInfrastructure(configuration);
        builder.Services.AddStakeholderManagement();
        builder.Services.AddStakeholderManagementInfrastructure(configuration);
        builder.Services.AddProjectDeliverables();
        builder.Services.AddProjectDeliverablesInfrastructure(configuration);
        builder.Services.AddProjectKpi();
        builder.Services.AddProjectKpiInfrastructure(configuration);
        builder.Services.AddProjectDocuments();
        builder.Services.AddProjectDocumentsInfrastructure(configuration);
        builder.Services.AddProgressManagement();
        builder.Services.AddProgressManagementInfrastructure(configuration);
        builder.Services.AddProjectHistory();
        builder.Services.AddProjectHistoryInfrastructure(configuration);
        builder.Services.AddWaterfallPlanning();
        builder.Services.AddWaterfallPlanningInfrastructure(configuration);
        builder.Services.AddAgilePlanning();
        builder.Services.AddAgilePlanningInfrastructure(configuration);
        builder.Services.AddContractManagement();
        builder.Services.AddContractManagementInfrastructure(configuration);
        builder.Services.AddProjectAccess(configuration);
        builder.Services.AddProjectAccessInfrastructure(configuration);

        UseInMemory<NexusCoreDbContext>(builder.Services);
        UseInMemory<ProjectManagementCoreDbContext>(builder.Services);
        UseInMemory<TeamDbContext>(builder.Services);
        UseInMemory<RiskManagementDbContext>(builder.Services);
        UseInMemory<StakeholderManagementDbContext>(builder.Services);
        UseInMemory<DeliverablesDbContext>(builder.Services);
        UseInMemory<KpiDbContext>(builder.Services);
        UseInMemory<ProjectDocumentsDbContext>(builder.Services);
        UseInMemory<ProgressDbContext>(builder.Services);
        UseInMemory<ProjectHistoryDbContext>(builder.Services, withInterceptors: false);
        UseInMemory<WaterfallDbContext>(builder.Services);
        UseInMemory<AgileDbContext>(builder.Services);
        UseInMemory<ContractsDbContext>(builder.Services);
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
        _app.MapDeliverableEndpoints();
        _app.MapKpiEndpoints();
        _app.MapProjectDocumentEndpoints();
        _app.MapProgressEndpoints();
        _app.MapProjectHistoryEndpoints();
        _app.MapTeamEndpoints();
        _app.MapWaterfallEndpoints();
        _app.MapAgileTaskEndpoints();
        _app.MapContractEndpoints();
        _app.MapProjectEndpoints();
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

    /// <summary>
    /// The context on an in-memory store, with the interceptors the module's own registration gives it (the history store has none on
    /// purpose: it records what the others save, and must not record itself).
    /// </summary>
    private static void UseInMemory<TContext>(IServiceCollection services, bool withInterceptors = true) where TContext : DbContext
    {
        var database = Guid.NewGuid().ToString();
        services.RemoveAll<DbContextOptions<TContext>>();
        services.AddDbContext<TContext>((provider, options) =>
        {
            options.UseInMemoryDatabase(database);
            if (withInterceptors)
            {
                options.AddInterceptors(provider.GetRequiredService<AuditingInterceptor>(), provider.GetRequiredService<DomainEventDispatchInterceptor>());
            }
        });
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
        project.Approve(); // the first charter is approved: the project's other sections are open (see ProjectReadiness)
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

    /// <summary>A deliverable of the project, put there without asking anyone (a KPI needs one of its own project).</summary>
    public async Task<Guid> DeliverableAsync(Guid tenant, Guid project)
    {
        using var scope = _app.Services.CreateScope();
        var deliverable = new Deliverable(Guid.NewGuid(), tenant, project, "Design document");
        await scope.ServiceProvider.GetRequiredService<IDeliverableRepository>().AddAsync(deliverable, default);
        await scope.ServiceProvider.GetRequiredService<IDeliverablesUnitOfWork>().SaveChangesAsync();
        return deliverable.Id;
    }

    public async Task<HttpResponseMessage> SendAsync(PmCaller? caller, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (caller is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", caller.Token);
        }

        request.Content = body switch
        {
            null => null,
            HttpContent content => content,
            _ => JsonContent.Create(body)
        };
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

/// <summary>The optional routes a module decided per project may have besides list, get, create and update.</summary>
[Flags]
public enum ProjectModuleRoutes
{
    None = 0,
    Delete = 1,
    Matrix = 2,
    Settings = 4,
    ForProjects = 8,
    Submit = 16,
    Analyze = 32,
    GetById = 64,
    All = Delete | Matrix | Settings | ForProjects | Submit | Analyze | GetById
}

/// <summary>
/// A module whose permissions are decided per project, described by its REST surface: always <c>{base}?projectId=</c>,
/// <c>POST {base}</c> and <c>PUT {base}/{id}</c>; and, as <see cref="Routes"/> says, <c>GET {base}/{id}</c>, <c>DELETE {base}/{id}</c>, <c>/matrix</c>, <c>/settings</c>,
/// <c>/for-projects</c>, <c>/{id}/submit-for-approval</c> and <c>/analyze</c>. Migrating another module adds one entry to
/// <see cref="ProjectScopedModules.All"/>.
/// </summary>
/// <summary>The routes of a module decided per project, as the safety net reads them.</summary>
public interface IProjectScopedRoutes
{
    string Name { get; }

    string BasePath { get; }

    /// <summary>Every route the module maps, as "METHOD /path" relative to <see cref="BasePath"/> ("/" for the base itself).</summary>
    IReadOnlyList<string> KnownRoutes { get; }
}

/// <summary>A read-only module decided per project: its one list route on a project (<paramref name="ListPath"/>: project -> path).</summary>
public sealed record ProjectScopedReadOnlyModule(string Name, string BasePath, string View, Func<Guid, string> ListPath, IReadOnlyList<string> KnownRoutes)
    : IProjectScopedRoutes
{
    public override string ToString() => Name;
}

/// <summary>
/// A module too varied for the shared shape, tested route by route by its own class (see <c>WaterfallHttpTests</c>). Listed here so the
/// safety net knows its routes and the permissions it declares.
/// </summary>
public sealed record ProjectScopedRouteSet(string Name, string BasePath, IReadOnlyList<string> Permissions, IReadOnlyList<string> KnownRoutes)
    : IProjectScopedRoutes
{
    public override string ToString() => Name;
}

/// <summary>What creates an item: the body (JSON, or any <see cref="HttpContent"/> such as an upload) and a query string for the base route.</summary>
public sealed record ItemRequest(object Body, string Query = "");

/// <param name="NewItem">What creates an item in a project: (host, tenant, project). It may put what the item needs in place first.</param>
public sealed record ProjectScopedModule(
    string Name,
    string BasePath,
    string View,
    string Create,
    string Edit,
    string Delete,
    Func<ProjectRolesHost, Guid, Guid, Task<ItemRequest>> NewItem,
    object UpdateItem,
    ProjectModuleRoutes Routes) : IProjectScopedRoutes
{
    /// <summary>The body of <c>PUT {base}/settings</c>: (tenant, project). Only with <see cref="ProjectModuleRoutes.Settings"/>.</summary>
    public Func<Guid, Guid, object>? Settings { get; init; }

    /// <summary>The body of <c>PUT {base}/{id}/status</c>, guarded by <see cref="Edit"/>, for a module that has it.</summary>
    public object? StatusChange { get; init; }

    /// <summary>
    /// Every route the module maps, as "METHOD /path" relative to <see cref="BasePath"/> ("/" for the base itself). Each one was checked to
    /// ask the project's roles (in the module's service tests); <see cref="ProjectScopedSafetyNetTests"/> fails when the module maps a route
    /// that is not listed here, so a new route cannot be added without its check.
    /// </summary>
    public required IReadOnlyList<string> KnownRoutes { get; init; }

    /// <summary>
    /// The module's other routes on one item, relative to <see cref="BasePath"/>: (project, item) -> (method, path, body). They are exercised
    /// with the rest, so each must ask the project's roles too.
    /// </summary>
    public Func<Guid, Guid, IEnumerable<(HttpMethod Method, string Path, object? Body)>>? ExtraRoutes { get; init; }

    public bool Has(ProjectModuleRoutes route) => (Routes & route) == route;

    /// <summary>The route and body that create an item in the project.</summary>
    public async Task<(string Path, object Body)> CreateRequestAsync(ProjectRolesHost host, Guid tenant, Guid project)
    {
        var item = await NewItem(host, tenant, project);
        return (BasePath + item.Query, item.Body);
    }

    public override string ToString() => Name;
}

public static class ProjectScopedModules
{
    public static IReadOnlyList<ProjectScopedModule> All { get; } =
    [
        new("Risk", "/api/project-management/risks",
            RiskPermissions.View, RiskPermissions.Create, RiskPermissions.Edit, RiskPermissions.Delete,
            (_, tenant, project) => Task.FromResult(new ItemRequest(new { tenantId = tenant, projectId = project, description = "Supplier delay", probabilityScore = 3, severityScore = 3, impactScore = 3 })),
            new { description = "Changed", probabilityScore = 2, severityScore = 2, impactScore = 2 },
            ProjectModuleRoutes.All)
        {
            Settings = (tenant, project) => new { tenantId = tenant, projectId = project },
            KnownRoutes =
            [
                "GET /", "POST /", "GET /{id:guid}", "PUT /{id:guid}", "DELETE /{id:guid}", "POST /{id:guid}/submit-for-approval",
                "GET /matrix", "POST /for-projects", "GET /settings", "PUT /settings", "POST /settings/for-projects", "POST /analyze",
                "PUT /{id:guid}/response-status", "GET /response-submissions", "POST /response-submissions", "POST /response-submissions/for-projects",
            ],
        },
        new("Stakeholder", "/api/project-management/stakeholders",
            StakeholderPermissions.View, StakeholderPermissions.Create, StakeholderPermissions.Edit, StakeholderPermissions.Delete,
            (_, tenant, project) => Task.FromResult(new ItemRequest(new { tenantId = tenant, projectId = project, name = "Supplier", isInternal = false, power = "High", interest = "High" })),
            new { name = "Changed", isInternal = false, power = "Low", interest = "Low" },
            ProjectModuleRoutes.All)
        {
            Settings = (tenant, project) => new { tenantId = tenant, projectId = project, manageClosely = "Meet weekly" },
            KnownRoutes =
            [
                "GET /", "POST /", "GET /{id:guid}", "PUT /{id:guid}", "DELETE /{id:guid}", "POST /{id:guid}/submit-for-approval",
                "GET /matrix", "POST /for-projects", "GET /settings", "PUT /settings", "POST /settings/for-projects", "POST /analyze",
            ],
        },
        new("Deliverables", "/api/project-management/deliverables",
            DeliverablePermissions.View, DeliverablePermissions.Create, DeliverablePermissions.Edit, DeliverablePermissions.Delete,
            (_, tenant, project) => Task.FromResult(new ItemRequest(new { tenantId = tenant, projectId = project, title = "Design document" })),
            new { title = "Changed" },
            ProjectModuleRoutes.GetById)
        {
            StatusChange = new { status = "InProgress" },
            KnownRoutes = ["GET /", "POST /", "GET /{id:guid}", "PUT /{id:guid}", "PUT /{id:guid}/status"],
        },
        new("Kpi", "/api/project-management/kpis",
            KpiPermissions.View, KpiPermissions.Create, KpiPermissions.Edit, KpiPermissions.Delete,
            async (host, tenant, project) => new ItemRequest(new
            {
                tenantId = tenant, projectId = project, deliverableId = await host.DeliverableAsync(tenant, project),
                type = "Lag", description = "On time", targetValue = 95,
            }),
            new { description = "Changed", targetValue = 90 },
            ProjectModuleRoutes.Delete | ProjectModuleRoutes.GetById)
        {
            KnownRoutes = ["GET /", "POST /", "GET /{id:guid}", "PUT /{id:guid}", "DELETE /{id:guid}"],
        },
        new("Documents", "/api/project-management/documents",
            ProjectDocumentPermissions.View, ProjectDocumentPermissions.Upload, ProjectDocumentPermissions.Edit, ProjectDocumentPermissions.Delete,
            (_, _, project) => Task.FromResult(new ItemRequest(PdfUpload(), $"?projectId={project}&description=Charter&documentType=Report")),
            new { description = "Changed", documentType = "Letter" },
            ProjectModuleRoutes.Delete | ProjectModuleRoutes.ForProjects | ProjectModuleRoutes.Submit | ProjectModuleRoutes.GetById)
        {
            ExtraRoutes = (project, id) =>
            [
                (HttpMethod.Get, $"/{id}/download", null),
                (HttpMethod.Get, $"/{id}/versions", null),
                (HttpMethod.Post, $"/{id}/versions", PdfUpload()),
                (HttpMethod.Get, $"/{id}/versions/1/download", null),
                (HttpMethod.Get, $"/{id}/summary", null),
                (HttpMethod.Get, $"/{id}/relevance?projectId={project}", null),
            ],
            KnownRoutes =
            [
                "GET /", "POST /", "GET /{id:guid}", "PUT /{id:guid}", "DELETE /{id:guid}", "POST /{id:guid}/submit-for-approval", "POST /for-projects",
                "GET /{id:guid}/download", "GET /{id:guid}/versions", "POST /{id:guid}/versions", "GET /{id:guid}/versions/{versionNumber:int}/download",
                "GET /{id:guid}/summary", "GET /{id:guid}/relevance",
            ],
        },
        new("DelayReasons", "/api/project-management/delay-reasons",
            DelayReasonPermissions.View, DelayReasonPermissions.Create, DelayReasonPermissions.Edit, DelayReasonPermissions.Delete,
            (_, tenant, project) => Task.FromResult(new ItemRequest(new
            {
                tenantId = tenant, projectId = project, registerDate = "2026-10-12", rootCause = "Other", description = "Late supplier", timeImpactDays = 5,
            })),
            new { registerDate = "2026-10-12", rootCause = "Funding", description = "Changed" },
            ProjectModuleRoutes.Delete | ProjectModuleRoutes.ForProjects | ProjectModuleRoutes.Submit | ProjectModuleRoutes.GetById)
        {
            KnownRoutes =
            [
                "GET /", "POST /", "GET /{id:guid}", "PUT /{id:guid}", "DELETE /{id:guid}", "POST /{id:guid}/submit-for-approval", "POST /for-projects",
            ],
        },
        new("ProgressUpdates", "/api/project-management/progress-updates",
            ProgressPermissions.View, ProgressPermissions.Create, ProgressPermissions.Edit, ProgressPermissions.Delete,
            (_, tenant, project) => Task.FromResult(new ItemRequest(new
            {
                tenantId = tenant, projectId = project, statusDescription = "On track", registerDate = "2026-10-12", plannedProgress = 40, actualProgress = 35,
            })),
            new { statusDescription = "Changed", plannedProgress = 45, actualProgress = 40 },
            ProjectModuleRoutes.Delete | ProjectModuleRoutes.ForProjects | ProjectModuleRoutes.Submit | ProjectModuleRoutes.GetById)
        {
            ExtraRoutes = (project, _) => [(HttpMethod.Get, $"/executive-summary?projectId={project}", null)],
            KnownRoutes =
            [
                "GET /", "POST /", "GET /{id:guid}", "PUT /{id:guid}", "DELETE /{id:guid}", "POST /{id:guid}/submit-for-approval", "POST /for-projects",
                "GET /executive-summary",
            ],
        },
        new("TeamMembers", "/api/project-management/team/members",
            TeamPermissions.View, TeamPermissions.ManageMembers, TeamPermissions.ManageMembers, TeamPermissions.ManageMembers,
            async (host, tenant, project) => new ItemRequest(new { tenantId = tenant, projectId = project, userId = (await host.UserAsync(tenant)).Id, roleTitle = "Engineer" }),
            new { roleTitle = "Lead engineer" },
            ProjectModuleRoutes.Delete | ProjectModuleRoutes.ForProjects)
        {
            // available-users and set are exercised by ProjectTeamHttpTests: the first needs ManageMembers to read, the second replaces the whole team.
            KnownRoutes = ["GET /", "POST /", "PUT /{memberId:guid}", "DELETE /{memberId:guid}", "POST /for-projects", "GET /available-users", "PUT /set"],
        },
        new("TeamGovernance", "/api/project-management/team/governance-roles",
            TeamPermissions.View, TeamPermissions.ManageGovernance, TeamPermissions.ManageGovernance, TeamPermissions.ManageGovernance,
            (_, tenant, project) => Task.FromResult(new ItemRequest(new { tenantId = tenant, projectId = project, title = "Sponsor" })),
            new { title = "Steering committee" },
            ProjectModuleRoutes.Delete)
        {
            KnownRoutes = ["GET /", "POST /", "PUT /{id:guid}", "DELETE /{id:guid}"],
        },
    ];

    /// <summary>A small PDF as the form an upload route takes.</summary>
    private static MultipartFormDataContent PdfUpload()
    {
        var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("%PDF-1.4 charter"));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        return new MultipartFormDataContent { { file, "file", "charter.pdf" } };
    }

    public static IReadOnlyList<ProjectScopedReadOnlyModule> ReadOnly { get; } =
    [
        new("History", "/api/project-management/history", ProjectHistoryPermissions.View, project => $"?projectId={project}", ["GET /"]),
    ];

    public static IReadOnlyList<ProjectScopedRouteSet> RouteSets { get; } =
    [
        new("Waterfall", "/api/project-management/waterfall",
            [WaterfallActivityPermissions.View, WaterfallActivityPermissions.Create, WaterfallActivityPermissions.Edit, WaterfallActivityPermissions.Delete],
            WaterfallHttpTests.KnownRoutes),
        new("Agile", "/api/project-management/agile",
            [Nexus.ProjectManagement.Agile.Permissions.AgilePermissions.View, Nexus.ProjectManagement.Agile.Permissions.AgilePermissions.Create,
             Nexus.ProjectManagement.Agile.Permissions.AgilePermissions.Edit, Nexus.ProjectManagement.Agile.Permissions.AgilePermissions.Delete],
            AgileHttpTests.KnownRoutes),
        new("Contracts", "/api/project-management/contracts",
            [Nexus.ProjectManagement.Contracts.Permissions.ContractPermissions.View, Nexus.ProjectManagement.Contracts.Permissions.ContractPermissions.Create,
             Nexus.ProjectManagement.Contracts.Permissions.ContractPermissions.Edit, Nexus.ProjectManagement.Contracts.Permissions.ContractPermissions.Delete,
             Nexus.ProjectManagement.Contracts.Permissions.ContractPermissions.ViewInvoices],
            ContractHttpTests.KnownRoutes),
        // The project itself: only edit, send and archive are decided per project; the rest of its routes are listed so a new one cannot slip in unchecked.
        new("Projects", "/api/project-management/projects",
            [ProjectPermissions.Edit, ProjectPermissions.Delete],
            ProjectCoreHttpTests.KnownRoutes),
    ];

    /// <summary>Every module decided per project, with or without items to create.</summary>
    public static IEnumerable<IProjectScopedRoutes> AllRoutes => All.Cast<IProjectScopedRoutes>().Concat(ReadOnly).Concat(RouteSets);

    public static TheoryData<string> ReadOnlyNames
    {
        get
        {
            var names = new TheoryData<string>();
            foreach (var module in ReadOnly)
            {
                names.Add(module.Name);
            }

            return names;
        }
    }

    public static ProjectScopedReadOnlyModule ReadOnlyNamed(string name) => ReadOnly.Single(module => module.Name == name);

    public static TheoryData<string> Names => NamesWith(ProjectModuleRoutes.None);

    /// <summary>The modules that have all of <paramref name="routes"/>.</summary>
    public static TheoryData<string> NamesWith(ProjectModuleRoutes routes)
    {
        var names = new TheoryData<string>();
        foreach (var module in All.Where(module => module.Has(routes)))
        {
            names.Add(module.Name);
        }

        return names;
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
    public static TheoryData<string> ModulesWithDelete => ProjectScopedModules.NamesWith(ProjectModuleRoutes.Delete);
    public static TheoryData<string> ModulesWithForProjects => ProjectScopedModules.NamesWith(ProjectModuleRoutes.ForProjects);
    public static TheoryData<string> ModulesWithAnalyze => ProjectScopedModules.NamesWith(ProjectModuleRoutes.Analyze);

    private async Task<HttpStatusCode> StatusAsync(PmCaller? caller, HttpMethod method, string path, object? body = null) =>
        (await host.SendAsync(caller, method, path, body)).StatusCode;

    private async Task<Guid> ItemAsync(ProjectScopedModule module, PmCaller by, Guid project)
    {
        var (path, body) = await module.CreateRequestAsync(host, by.Tenant, project);
        var created = await host.SendAsync(by, HttpMethod.Post, path, body);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        return (await host.JsonAsync(created)).GetProperty("id").GetGuid();
    }

    /// <summary>Every route of the module that touches one existing item or the project, with the status a refused caller gets: all 403.</summary>
    private IEnumerable<(HttpMethod Method, string Path, object? Body)> GuardedRoutes(
        ProjectScopedModule module, PmCaller caller, Guid project, Guid id, (string Path, object Body) newItem)
    {
        yield return (HttpMethod.Get, $"{module.BasePath}?projectId={project}", null);
        if (module.Has(ProjectModuleRoutes.GetById))
        {
            yield return (HttpMethod.Get, $"{module.BasePath}/{id}", null);
        }

        yield return (HttpMethod.Post, newItem.Path, newItem.Body);
        yield return (HttpMethod.Put, $"{module.BasePath}/{id}", module.UpdateItem);
        if (module.StatusChange is { } status)
        {
            yield return (HttpMethod.Put, $"{module.BasePath}/{id}/status", status);
        }

        if (module.Has(ProjectModuleRoutes.Matrix))
        {
            yield return (HttpMethod.Get, $"{module.BasePath}/matrix?projectId={project}", null);
        }

        if (module.Has(ProjectModuleRoutes.Settings))
        {
            yield return (HttpMethod.Get, $"{module.BasePath}/settings?projectId={project}", null);
            yield return (HttpMethod.Put, $"{module.BasePath}/settings", module.Settings!(caller.Tenant, project));
        }

        if (module.Has(ProjectModuleRoutes.Submit))
        {
            yield return (HttpMethod.Post, $"{module.BasePath}/{id}/submit-for-approval", null);
        }

        if (module.Has(ProjectModuleRoutes.Analyze))
        {
            yield return (HttpMethod.Post, $"{module.BasePath}/analyze?projectId={project}&projectContext=x", null);
        }

        foreach (var (method, path, body) in module.ExtraRoutes?.Invoke(project, id) ?? [])
        {
            yield return (method, module.BasePath + path, body);
        }

        if (module.Has(ProjectModuleRoutes.Delete))
        {
            yield return (HttpMethod.Delete, $"{module.BasePath}/{id}", null);
        }
    }

    [Fact]
    public void EveryModuleDeclaringPerProjectPermissions_IsInTheTable()
    {
        // A module that declares its permissions per project must be exercised here: without its service checks every signed-in user would pass.
        using var scope = host.ServicesForTests.CreateScope();
        var declared = scope.ServiceProvider.GetServices<IPermissionCatalog>()
            .SelectMany(catalog => catalog.GetPermissions())
            .Where(permission => permission.Scope == PermissionScope.Project && permission.Module != "ProjectAccess")
            .Select(permission => permission.Name)
            .Where(name => name.EndsWith(".View") || name.EndsWith(".Create") || name.EndsWith(".Edit") || name.EndsWith(".Delete"))
            .ToList();
        var tested = ProjectScopedModules.All.SelectMany(module => new[] { module.View, module.Create, module.Edit, module.Delete })
            .Concat(ProjectScopedModules.ReadOnly.Select(module => module.View))
            .Concat(ProjectScopedModules.RouteSets.SelectMany(set => set.Permissions))
            .ToHashSet();

        Assert.NotEmpty(declared);
        Assert.Empty(declared.Except(tested));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task AManagerWithNoOrganizationWidePermission_UsesEveryRoute_ThroughTheWholePipeline(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);
        var id = await ItemAsync(module, s.Manager, s.ProjectId);
        var newItem = await module.CreateRequestAsync(host, s.Manager.Tenant, s.ProjectId);

        foreach (var (method, path, body) in GuardedRoutes(module, s.Manager, s.ProjectId, id, newItem))
        {
            var status = await StatusAsync(s.Manager, method, path, body);
            // Allowed: the route does its work (an analyze route reaches the missing analyzer, "not configured").
            Assert.True(status is HttpStatusCode.OK or HttpStatusCode.NoContent or HttpStatusCode.NotImplemented, $"{method} {path}: {status}");
        }
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task TheOwnerHoldsWhatTheManagerDoes(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);

        var (path, body) = await module.CreateRequestAsync(host, s.Owner.Tenant, s.ProjectId);

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Owner, HttpMethod.Post, path, body));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task ATeamMemberMayLookByDefault_ButNotChange(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);
        var id = await ItemAsync(module, s.Manager, s.ProjectId);
        var newItem = await module.CreateRequestAsync(host, s.Member.Tenant, s.ProjectId);

        foreach (var (method, path, body) in GuardedRoutes(module, s.Member, s.ProjectId, id, newItem))
        {
            var status = await StatusAsync(s.Member, method, path, body);
            Assert.True(
                method == HttpMethod.Get ? status is HttpStatusCode.OK or HttpStatusCode.NotImplemented : status == HttpStatusCode.Forbidden,
                $"{method} {path}: {status}");
        }
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task APersonWithNoRoleInTheProject_IsRefusedOnEveryRoute(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);
        var id = await ItemAsync(module, s.Manager, s.ProjectId);
        var newItem = await module.CreateRequestAsync(host, s.Outsider.Tenant, s.ProjectId);

        foreach (var (method, path, body) in GuardedRoutes(module, s.Outsider, s.ProjectId, id, newItem))
        {
            Assert.True(HttpStatusCode.Forbidden == await StatusAsync(s.Outsider, method, path, body), $"{method} {path}");
        }
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task AnOrganizationWideGrantOfTheModulesPermissions_NoLongerOpensAProject(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);
        var id = await ItemAsync(module, s.Manager, s.ProjectId);
        var claimOnly = await host.UserAsync(null, module.View, module.Create, module.Edit, module.Delete);
        var newItem = await module.CreateRequestAsync(host, claimOnly.Tenant, s.ProjectId);

        foreach (var (method, path, body) in GuardedRoutes(module, claimOnly, s.ProjectId, id, newItem))
        {
            Assert.True(HttpStatusCode.Forbidden == await StatusAsync(claimOnly, method, path, body), $"{method} {path}");
        }
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task AnAdministratorWithManageAll_IsNotLimitedByRoles(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);
        var admin = await host.UserAsync(null, ProjectPermissions.ManageAll);

        var id = await ItemAsync(module, admin, s.ProjectId);

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(admin, HttpMethod.Get, $"{module.BasePath}?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(admin, HttpMethod.Put, $"{module.BasePath}/{id}", module.UpdateItem));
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
        var (path, body) = await module.CreateRequestAsync(host, otherTenant, s.ProjectId);
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(foreignAdmin, HttpMethod.Post, path, body));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task NothingCanBeCreatedInAProjectThatDoesNotExist(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var anyone = await host.UserAsync();
        var admin = await host.UserAsync(null, ProjectPermissions.ManageAll);
        var nowhere = Guid.NewGuid();

        var byAnyone = await module.CreateRequestAsync(host, anyone.Tenant, nowhere);
        var byAdmin = await module.CreateRequestAsync(host, admin.Tenant, nowhere);

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(anyone, HttpMethod.Post, byAnyone.Path, byAnyone.Body));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(admin, HttpMethod.Post, byAdmin.Path, byAdmin.Body));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task AnUnauthenticatedRequest_IsRefused(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(null, HttpMethod.Get, $"{module.BasePath}?projectId={s.ProjectId}"));
    }

    [Theory]
    [MemberData(nameof(ModulesWithForProjects))]
    public async Task AListAcrossProjects_HoldsOnlyWhatThePersonMayView(string name)
    {
        var module = ProjectScopedModules.Named(name);
        var s = await ProjectRolesScene.CreateAsync(host);
        var elsewhere = await host.UserAsync();
        var otherProject = await host.ProjectAsync(host.Tenant, elsewhere.Id, elsewhere.Id);
        var mine = await ItemAsync(module, s.Manager, s.ProjectId);
        var theirs = await ItemAsync(module, elsewhere, otherProject);

        var response = await host.SendAsync(s.Manager, HttpMethod.Post, $"{module.BasePath}/for-projects", new { projectIds = new[] { s.ProjectId, otherProject } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var listed = (await host.JsonAsync(response)).EnumerateArray().ToList();
        Assert.Contains(mine, listed.Select(item => item.GetProperty("id").GetGuid()));
        Assert.DoesNotContain(theirs, listed.Select(item => item.GetProperty("id").GetGuid()));
        Assert.All(listed, item => Assert.Equal(s.ProjectId, item.GetProperty("projectId").GetGuid()));
    }

    [Theory]
    [MemberData(nameof(ModulesWithAnalyze))]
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
    [MemberData(nameof(ModulesWithDelete))]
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
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Manager, HttpMethod.Get, $"{module.BasePath}?projectId={s.ProjectId}"));
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(s.Manager, HttpMethod.Delete, $"{module.BasePath}/{there}"));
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
        Assert.Contains(DeliverablePermissions.View, mine);
        Assert.Contains(KpiPermissions.View, mine);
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
    [Fact]
    public async Task OpeningAProject_StaysOrganizationWide_WhileProjectRolesAreOff()
    {
        var manager = await host.UserAsync();
        var project = await host.ProjectAsync(host.Tenant, manager.Id, manager.Id);
        var holder = await host.UserAsync(null, ProjectPermissions.View);

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(holder, HttpMethod.Get, $"/api/project-management/projects/{project}")).StatusCode);
    }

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
        var byHolder = await module.CreateRequestAsync(host, host.Tenant, projectId);
        var byManager = await module.CreateRequestAsync(host, host.Tenant, projectId);

        // Holding the permission is enough, whatever one's part in the project; the project's manager without it is refused.
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(holder, HttpMethod.Post, byHolder.Path, byHolder.Body));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(holder, HttpMethod.Get, $"{module.BasePath}?projectId={projectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(manager, HttpMethod.Post, byManager.Path, byManager.Body));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(manager, HttpMethod.Get, $"{module.BasePath}?projectId={projectId}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(manager, HttpMethod.Put, $"{module.BasePath}/{Guid.NewGuid()}", module.UpdateItem));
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
        Assert.Empty(scope.ServiceProvider.GetServices<IScopedPermissionDecider>());
        Assert.All(ProjectScopedModules.All, module => Assert.Equal(PermissionScope.Global, scopes.Of(module.View)));
    }
}

/// <summary>
/// The safety net for modules decided per project. Their endpoint policies no longer look at the user's own grants (the service decides,
/// in the project), so a route whose service forgets to ask would be open to anyone signed in. These tests fail the build when a migrated
/// module maps a route nobody has listed, or when a module declares per-project permissions but is not exercised by these HTTP tests.
/// </summary>
public sealed class ProjectScopedSafetyNetTests(ProjectRolesEnabledHost host) : IClassFixture<ProjectRolesEnabledHost>
{
    private static string Key(string method, string pattern) => $"{method} {pattern}";

    private static IEnumerable<(string Method, string Path, IReadOnlyList<string> Policies)> Describe(Microsoft.AspNetCore.Routing.RouteEndpoint endpoint)
    {
        var path = "/" + (endpoint.RoutePattern.RawText ?? string.Empty).Trim('/');
        var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(data => data.Policy).OfType<string>().ToList();
        var methods = endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? ["*"];
        return methods.Select(method => (method, path, (IReadOnlyList<string>)policies));
    }

    [Fact]
    public void EveryRouteOfAMigratedModule_OrGuardedByAPerProjectPermission_IsKnown()
    {
        using var scope = host.ServicesForTests.CreateScope();
        var scopes = scope.ServiceProvider.GetRequiredService<PermissionScopeMap>();
        var unknown = new List<string>();

        foreach (var (method, path, policies) in host.Endpoints().SelectMany(Describe))
        {
            var module = ProjectScopedModules.AllRoutes.FirstOrDefault(m => path == m.BasePath || path.StartsWith(m.BasePath + "/", StringComparison.Ordinal));
            var perProject = policies.Any(policy => scopes.Of(policy) == PermissionScope.Project);
            if (module is null && !perProject)
            {
                continue;
            }

            var relative = module is null ? path : "/" + path[module.BasePath.Length..].Trim('/');
            if (module is null || !module.KnownRoutes.Contains(Key(method, relative)))
            {
                unknown.Add(Key(method, path));
            }
        }

        // A route here was added to a module decided per project without being listed (and checked): add its service check, a row in the
        // module's service tests, and the route to the module's KnownRoutes.
        Assert.Empty(unknown);
    }

    [Fact]
    public void EveryKnownRoute_IsStillMapped()
    {
        var mapped = host.Endpoints().SelectMany(Describe).Select(route => Key(route.Method, route.Path)).ToHashSet();

        var stale = ProjectScopedModules.AllRoutes
            .SelectMany(module => module.KnownRoutes.Select(route =>
            {
                var parts = route.Split(' ', 2);
                return Key(parts[0], parts[1] == "/" ? module.BasePath : module.BasePath + parts[1]);
            }))
            .Where(route => !mapped.Contains(route))
            .ToList();

        Assert.Empty(stale);
    }

    [Fact]
    public void EveryModuleDeclaringPerProjectPermissions_IsComposedInTheTestHost()
    {
        // Every permission catalogue in the solution, whether or not this host installs its module.
        var catalogues = Directory.GetFiles(AppContext.BaseDirectory, "Nexus.*.dll")
            .Select(file => System.Reflection.Assembly.Load(System.Reflection.AssemblyName.GetAssemblyName(file)))
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => typeof(IPermissionCatalog).IsAssignableFrom(type) && type is { IsAbstract: false, IsInterface: false } && type.GetConstructor(Type.EmptyTypes) is not null)
            .Select(type => (IPermissionCatalog)Activator.CreateInstance(type)!)
            .ToList();
        var declaringModules = catalogues
            .SelectMany(catalog => catalog.GetPermissions())
            .Where(permission => permission.Scope == PermissionScope.Project && permission.Module != "ProjectAccess")
            .Select(permission => permission.Module)
            .ToHashSet();

        using var scope = host.ServicesForTests.CreateScope();
        var composed = scope.ServiceProvider.GetServices<IPermissionCatalog>().SelectMany(c => c.GetPermissions()).Select(p => p.Module).ToHashSet();

        Assert.NotEmpty(declaringModules);
        Assert.Empty(declaringModules.Except(composed));
    }
}

/// <summary>Read-only modules decided per project (a project's history): whoever has a role in the project may read, nobody else.</summary>
public sealed class ProjectScopedReadOnlyHttpTests(ProjectRolesEnabledHost host) : IClassFixture<ProjectRolesEnabledHost>
{
    public static TheoryData<string> Modules => ProjectScopedModules.ReadOnlyNames;

    private async Task<HttpStatusCode> StatusAsync(PmCaller? caller, string path) => (await host.SendAsync(caller, HttpMethod.Get, path)).StatusCode;

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task TheProjectsRolesMayRead_AndNobodyElse(string name)
    {
        var module = ProjectScopedModules.ReadOnlyNamed(name);
        var s = await ProjectRolesScene.CreateAsync(host);
        var path = module.BasePath + module.ListPath(s.ProjectId);
        var claimOnly = await host.UserAsync(null, module.View);
        var foreignAdmin = await host.UserAsync(await host.NewTenantAsync(), ProjectPermissions.ManageAll);
        var admin = await host.UserAsync(null, ProjectPermissions.ManageAll);

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Manager, path));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Owner, path));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(s.Member, path));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(admin, path));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Outsider, path));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(claimOnly, path));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(foreignAdmin, path));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(s.Member, module.BasePath + module.ListPath(Guid.NewGuid())));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(null, path));
    }
}

/// <summary>Read-only modules without project roles: the user's own permission decides, as before.</summary>
public sealed class ProjectScopedReadOnlyDisabledHttpTests(ProjectRolesDisabledHost host) : IClassFixture<ProjectRolesDisabledHost>
{
    public static TheoryData<string> Modules => ProjectScopedModules.ReadOnlyNames;

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task TheUsersOwnPermissionDecides(string name)
    {
        var module = ProjectScopedModules.ReadOnlyNamed(name);
        var manager = await host.UserAsync();
        var path = module.BasePath + module.ListPath(await host.ProjectAsync(host.Tenant, manager.Id, manager.Id));
        var holder = await host.UserAsync(null, module.View);

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(holder, HttpMethod.Get, path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(manager, HttpMethod.Get, path)).StatusCode);
    }
}

/// <summary>The two team routes outside the shared shape: picking people to add, and replacing the whole team.</summary>
public sealed class ProjectTeamHttpTests(ProjectRolesEnabledHost host) : IClassFixture<ProjectRolesEnabledHost>
{
    private const string Members = "/api/project-management/team/members";

    [Fact]
    public async Task ThePeopleToPickFrom_AreForWhoeverMayChangeTheTeam_NotWhoeverMaySeeIt()
    {
        var s = await ProjectRolesScene.CreateAsync(host);
        var path = $"{Members}/available-users?projectId={s.ProjectId}";

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(s.Manager, HttpMethod.Get, path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(s.Member, HttpMethod.Get, path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(s.Outsider, HttpMethod.Get, path)).StatusCode);
    }

    [Fact]
    public async Task ReplacingTheTeam_IsForWhoeverMayChangeIt_AndDecidesWhoIsAMember()
    {
        var s = await ProjectRolesScene.CreateAsync(host);
        var newcomer = await host.UserAsync();
        var body = new { tenantId = host.Tenant, projectId = s.ProjectId, userIds = new[] { newcomer.Id } };
        var list = $"/api/project-management/risks?projectId={s.ProjectId}";

        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(s.Member, HttpMethod.Put, $"{Members}/set", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(newcomer, HttpMethod.Get, list)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(s.Manager, HttpMethod.Put, $"{Members}/set", body)).StatusCode);

        // The team is the member role: the newcomer may now look, and the one who was replaced may not.
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(newcomer, HttpMethod.Get, list)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(s.Member, HttpMethod.Get, list)).StatusCode);
    }
}
