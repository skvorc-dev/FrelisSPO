using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer.Golden;

public sealed class SqlServerGeneratedKeyMigrationGoldenTests
{
    [Fact]
    public void MigrationDeclaresTheGeneratedPrimaryKey()
    {
        var provider = new SqlServerProvider("Server=localhost,1;Database=offline");
        GoldenSql.VerifyText("migration-generated-key", global::Frelis.SPO.Tests.Conformance.GeneratedKeyMigrationTests.InitialSql(provider));
    }

    [Fact]
    public void TheInsertOmitsTheIdentityAndReadsItInItsOwnBatch()
    {
        var table = new SchemaTable("DkEntry",
            [new SchemaColumn("Id", SpoStorageType.Int64, false) { IsGenerated = true }, new SchemaColumn("Name", SpoStorageType.String, false)],
            ["Id"]);
        var renderer = new SqlRenderer(new SqlServerDialect("dbo"), static (_, value, _) => value ?? DBNull.Value);
        var sql = renderer.Insert(table, [0L, "entry"]);
        Assert.Contains("([Name]) VALUES", sql.Text, StringComparison.Ordinal);
        Assert.Contains("CONVERT(bigint, SCOPE_IDENTITY())", sql.Text, StringComparison.Ordinal);
        Assert.Single(sql.Parameters);
    }
}
