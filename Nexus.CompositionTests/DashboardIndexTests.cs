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

    // ----------------------------------------------------------------- the read-path indexes (2026-12-03)

    private static string ReadPathScript() => SchemaUpgradeVerifier.Normalise(SchemaUpgradeVerifier.ReadScript("2026-12-03-add-read-path-indexes.sql"));

    [Fact]
    public void ReadPathIndexes_OfProjects_ModelHelperAndScriptAgree_AndItOnlyAddsAnIndex()
    {
        using var db = new ProjectManagementCoreDbContext(new DbContextOptionsBuilder<ProjectManagementCoreDbContext>()
            .UseSqlServer("Server=.;Database=ModelOnly;Trusted_Connection=True;TrustServerCertificate=True").Options);
        const string ddl = "CREATE INDEX [IX_Projects_TenantId_StartDate_EndDate] ON [project_management].[Projects] ([TenantId], [StartDate], [EndDate]) INCLUDE ([Name], [Status], [ApprovalStatus], [CreatedAtUtc]);";

        Assert.Contains(ddl, db.Database.GenerateCreateScript());
        Assert.Contains(SchemaUpgradeVerifier.Normalise(ddl), SchemaUpgradeVerifier.Normalise(string.Join("\n", SchemaUpgradeVerifier.ReadHelperStatements(typeof(ProjectReadPathIndexSchemaUpgrade)))));
        Assert.Contains(SchemaUpgradeVerifier.Normalise(ddl), ReadPathScript());
        SchemaUpgradeVerifier.AssertAdditiveOnly("2026-12-03-add-read-path-indexes.sql", typeof(ProjectReadPathIndexSchemaUpgrade));
    }

    [Fact]
    public void ReadPathIndexes_OfActions_ModelHelperAndScriptAgree_AndItOnlyAddsIndexes()
    {
        using var db = new ActionsDbContext(new DbContextOptionsBuilder<ActionsDbContext>()
            .UseSqlServer("Server=.;Database=ModelOnly;Trusted_Connection=True;TrustServerCertificate=True").Options);
        string[] ddl =
        [
            "CREATE INDEX [IX_Actions_TenantId_ResponsibleUserId] ON [actions].[Actions] ([TenantId], [ResponsibleUserId]) INCLUDE ([Status], [EndDate]);",
            "CREATE INDEX [IX_Actions_TenantId_StartDate_EndDate] ON [actions].[Actions] ([TenantId], [StartDate], [EndDate]) INCLUDE ([Title], [Status], [CreatedAtUtc]);"
        ];
        var helper = SchemaUpgradeVerifier.Normalise(string.Join("\n", SchemaUpgradeVerifier.ReadHelperStatements(typeof(ActionsReadPathIndexSchemaUpgrade))));

        foreach (var statement in ddl)
        {
            Assert.Contains(statement, db.Database.GenerateCreateScript());
            Assert.Contains(SchemaUpgradeVerifier.Normalise(statement), helper);
            Assert.Contains(SchemaUpgradeVerifier.Normalise(statement), ReadPathScript());
        }

        SchemaUpgradeVerifier.AssertAdditiveOnly("2026-12-03-add-read-path-indexes.sql", typeof(ActionsReadPathIndexSchemaUpgrade));
    }
}
