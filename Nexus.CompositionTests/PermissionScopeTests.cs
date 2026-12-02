using System.Text.Json;
using NexusCore.Application.Identity.Permissions;

namespace Nexus.CompositionTests;

/// <summary>
/// A permission's scope is catalogue metadata that defaults to Global, so every definition written before scopes existed
/// (and every host that never declares a Project one) behaves exactly as before.
/// </summary>
public sealed class PermissionScopeTests(AccessControlTests.Host host) : IClassFixture<AccessControlTests.Host>
{
    private sealed class Catalog(params PermissionDefinition[] permissions) : IPermissionCatalog
    {
        public IReadOnlyList<PermissionDefinition> GetPermissions() => permissions;
    }

    [Fact]
    public void ADefinitionWithoutAScope_IsGlobal()
    {
        var definition = new PermissionDefinition("users.view", "Identity", "مشاهده کاربران");

        Assert.Equal(PermissionScope.Global, definition.Scope);
    }

    [Fact]
    public void TheMap_ReadsEachDeclaredScope_AndTreatsAnUnknownPermissionAsGlobal()
    {
        var map = new PermissionScopeMap(
        [
            new Catalog(new PermissionDefinition("Risks.Edit", "RiskManagement", "ویرایش ریسک‌ها", PermissionScope.Project)),
            new Catalog(new PermissionDefinition("Projects.Create", "ProjectManagement", "ایجاد پروژه"))
        ]);

        Assert.Equal(PermissionScope.Project, map.Of("Risks.Edit"));
        Assert.Equal(PermissionScope.Global, map.Of("Projects.Create"));
        Assert.Equal(PermissionScope.Global, map.Of("left.over.from.a.module.not.installed"));
    }

    [Fact]
    public void ThePermissionNamesAreMatchedExactly()
    {
        var map = new PermissionScopeMap([new Catalog(new PermissionDefinition("Risks.Edit", "RiskManagement", "ویرایش ریسک‌ها", PermissionScope.Project))]);

        Assert.Equal(PermissionScope.Global, map.Of("risks.edit"));
    }

    [Fact]
    public void ADuplicateDeclaration_DoesNotBreakTheMap()
    {
        var shared = new PermissionDefinition("Risks.View", "RiskManagement", "مشاهده فهرست ریسک‌ها", PermissionScope.Project);

        var map = new PermissionScopeMap([new Catalog(shared), new Catalog(shared)]);

        Assert.Equal(PermissionScope.Project, map.Of("Risks.View"));
    }

    [Fact]
    public async Task TheListedPermissions_CarryAScope_AndAllOfThemAreGlobalUntilAModuleDeclaresOtherwise()
    {
        var response = await host.SendAsync(host.Admin, HttpMethod.Get, "/api/identity/permissions");
        var groups = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var permissions = groups.EnumerateArray().SelectMany(group => group.GetProperty("permissions").EnumerateArray()).ToList();

        Assert.NotEmpty(permissions);
        Assert.All(permissions, permission => Assert.Equal("Global", permission.GetProperty("scope").GetString()));
    }
}
