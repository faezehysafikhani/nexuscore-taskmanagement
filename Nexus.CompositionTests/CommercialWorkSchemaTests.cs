using Microsoft.EntityFrameworkCore;
using Nexus.Integrations.CommercialWork;

namespace Nexus.CompositionTests;

/// <summary>The start-up SQL creates the tables the model reads and writes: every table and column of the model is in it (SQL Server itself is not available to the tests).</summary>
public sealed class CommercialWorkSchemaTests : IDisposable
{
    private readonly CommercialWorkKit _k = new();
    public void Dispose() => _k.Dispose();

    [Fact]
    public void EveryTableAndColumnOfTheModel_IsInTheStartUpSql()
    {
        var sql = string.Join('\n', CommercialWorkSchema.ExtensionsSql, CommercialWorkSchema.PoolSql, CommercialWorkSchema.OkrSql);
        foreach (var entity in _k.Work.Model.GetEntityTypes())
        {
            var table = entity.GetTableName()!;
            var start = sql.IndexOf($"CREATE TABLE [commercial_work].[{table}]", StringComparison.Ordinal);
            Assert.True(start >= 0, $"table {table} is not created");
            var block = sql[start..sql.IndexOf("CONSTRAINT", start, StringComparison.Ordinal)];
            foreach (var property in entity.GetProperties())
            {
                Assert.Contains($"[{property.GetColumnName()}]", block);
                Assert.Equal(property.IsNullable, block.Split('\n').First(l => l.Contains($"[{property.GetColumnName()}]")).Contains(" NULL,", StringComparison.Ordinal) && !block.Split('\n').First(l => l.Contains($"[{property.GetColumnName()}]")).Contains("NOT NULL"));
            }
        }
    }

    [Fact]
    public void TheSql_IsIdempotent_AndMakesItsSchemaFirst()
    {
        foreach (var sql in new[] { CommercialWorkSchema.ExtensionsSql, CommercialWorkSchema.PoolSql, CommercialWorkSchema.OkrSql })
        {
            Assert.Contains("IF SCHEMA_ID(N'commercial_work') IS NULL", sql);
            Assert.DoesNotContain("DROP ", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ALTER TABLE", sql, StringComparison.OrdinalIgnoreCase);
            // Every CREATE TABLE sits behind an existence check.
            Assert.Equal(System.Text.RegularExpressions.Regex.Matches(sql, "CREATE TABLE").Count, System.Text.RegularExpressions.Regex.Matches(sql, @"IF OBJECT_ID\(N'\[commercial_work\]").Count);
        }
    }
}
