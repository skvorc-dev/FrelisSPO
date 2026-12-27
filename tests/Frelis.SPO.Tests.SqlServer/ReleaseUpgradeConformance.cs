using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

[Collection(SchemaChangeCollection.Name)]
public sealed class ReleaseUpgradeTests(SqlServerFixture fixture)
    : global::Frelis.SPO.Tests.UpgradeFixtures.ReleaseUpgradeTests(fixture, "sqlserver"), IClassFixture<SqlServerFixture>
{
    protected override void RestoreFixtureSql(string script)
    {
        var database = (SqlServerDatabase)Db;
        SqlServerDatabase.Execute(database.ConnectionString,
            script.Replace("[dbo].", $"[{database.Schema}].", StringComparison.Ordinal));
    }
}
