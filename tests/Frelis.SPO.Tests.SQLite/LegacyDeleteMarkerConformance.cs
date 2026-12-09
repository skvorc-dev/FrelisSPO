using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class LegacyDeleteMarkerTests(SqliteFixture fixture) : Conformance.LegacyDeleteMarkerTests(fixture), IClassFixture<SqliteFixture>;

public sealed class LegacyWiringTests(SqliteFixture fixture) : Conformance.LegacyWiringTests(fixture), IClassFixture<SqliteFixture>
{
    protected override string KeyDefinition => "INTEGER PRIMARY KEY AUTOINCREMENT";
    protected override string IntegerType => "INTEGER";
    protected override string ClockType => "INTEGER";
    protected override string ActorType => "TEXT";

    protected override void VerifyWrites(string sql) => GoldenSql.VerifyText("legacy-link-writes", sql, testFile: GoldenFolder());

    private static string GoldenFolder([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        Path.Combine(Path.GetDirectoryName(file)!, "Golden", "x.cs");
}

public sealed class LegacyLinkShapeTests(SqliteFixture fixture) : Conformance.LegacyLinkShapeTests(fixture), IClassFixture<SqliteFixture>;
