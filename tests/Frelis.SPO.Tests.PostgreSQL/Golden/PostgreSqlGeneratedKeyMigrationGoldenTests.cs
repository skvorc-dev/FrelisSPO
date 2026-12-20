using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Tests.Golden;
using Npgsql;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL.Golden;

public sealed class PostgreSqlGeneratedKeyMigrationGoldenTests
{
    [Fact]
    public void MigrationDeclaresTheGeneratedPrimaryKey()
    {
        using var source = NpgsqlDataSource.Create("Host=localhost;Port=1;Database=offline;Username=offline");
        GoldenSql.VerifyText("migration-generated-key", global::Frelis.SPO.Tests.Conformance.GeneratedKeyMigrationTests.InitialSql(new PostgreSqlProvider(source)));
    }
}
