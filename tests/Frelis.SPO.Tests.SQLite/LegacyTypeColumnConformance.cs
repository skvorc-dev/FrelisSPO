using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class LegacyTypeColumnTests(SqliteFixture fixture) : Conformance.LegacyTypeColumnTests(fixture), IClassFixture<SqliteFixture>
{
    protected override string GeneratedIdColumn => "INTEGER PRIMARY KEY AUTOINCREMENT";
}
