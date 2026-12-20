using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SQLite.Golden;

public sealed class SqliteGeneratedKeyMigrationGoldenTests
{
    [Fact]
    public void MigrationDeclaresTheGeneratedPrimaryKey() =>
        GoldenSql.VerifyText("migration-generated-key", global::Frelis.SPO.Tests.Conformance.GeneratedKeyMigrationTests.InitialSql(new SqliteProvider()));
}
