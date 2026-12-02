using Microsoft.EntityFrameworkCore;
using Nexus.Actions.Infrastructure;
using Nexus.ProjectManagement.Core.Infrastructure;

namespace Nexus.CompositionTests;

/// <summary>The two indexes the dashboard's counts use: the model, the start-up helper and the SQL script must all say the same.</summary>
public sealed class DashboardIndexTests
{
    private static string ScriptText() => SchemaUpgradeVerifier.Normalise(SchemaUpgradeVerifier.ReadScript("2026-12-02-add-dashboard-indexes.sql"));

    [Fact]
    public void ProjectIndex_ModelHelperAndScriptAgree_AndItOnlyAddsAnIndex()
    {
        using var db = new ProjectManagementCoreDbContext(new DbContextOptionsBuilder<ProjectManagementCoreDbContext>()
            .UseSqlServer("Server=.;Database=ModelOnly;Trusted_Connection=True;TrustServerCertificate=True").Options);
        const string ddl = "CREATE INDEX [IX_Projects_TenantId_Status_ApprovalStatus] ON [project_management].[Projects] ([TenantId], [Status], [ApprovalStatus]);";

        Assert.Contains(ddl, db.Database.GenerateCreateScript());
        Assert.Contains(SchemaUpgradeVerifier.Normalise(ddl), SchemaUpgradeVerifier.Normalise(string.Join("\n", SchemaUpgradeVerifier.ReadHelperStatements(typeof(ProjectDashboardIndexSchemaUpgrade)))));
        Assert.Contains(SchemaUpgradeVerifier.Normalise(ddl), ScriptText());
        SchemaUpgradeVerifier.AssertAdditiveOnly("2026-12-02-add-dashboard-indexes.sql", typeof(ProjectDashboardIndexSchemaUpgrade));
    }

    [Fact]
    public void ActionIndex_ModelHelperAndScriptAgree_AndItOnlyAddsAnIndex()
    {
        using var db = new ActionsDbContext(new DbContextOptionsBuilder<ActionsDbContext>()
            .UseSqlServer("Server=.;Database=ModelOnly;Trusted_Connection=True;TrustServerCertificate=True").Options);
        const string ddl = "CREATE INDEX [IX_Actions_TenantId_Status] ON [actions].[Actions] ([TenantId], [Status]);";

        Assert.Contains(ddl, db.Database.GenerateCreateScript());
        Assert.Contains(SchemaUpgradeVerifier.Normalise(ddl), SchemaUpgradeVerifier.Normalise(string.Join("\n", SchemaUpgradeVerifier.ReadHelperStatements(typeof(ActionsDashboardIndexSchemaUpgrade)))));
        Assert.Contains(SchemaUpgradeVerifier.Normalise(ddl), ScriptText());
        SchemaUpgradeVerifier.AssertAdditiveOnly("2026-12-02-add-dashboard-indexes.sql", typeof(ActionsDashboardIndexSchemaUpgrade));
    }
}
