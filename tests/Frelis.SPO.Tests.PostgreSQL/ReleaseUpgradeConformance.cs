using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class ReleaseUpgradeTests(PostgreSqlFixture fixture)
    : global::Frelis.SPO.Tests.UpgradeFixtures.ReleaseUpgradeTests(fixture, "postgresql"), IClassFixture<PostgreSqlFixture>
{
    protected override void RestoreFixtureSql(string script)
    {
        var schema = Db.Scalar("SELECT current_schema()") as string
            ?? throw new InvalidOperationException("The PostgreSQL fixture has no schema.");
        Db.Execute(script.Replace("\"public\".", $"\"{schema}\".", StringComparison.Ordinal));
    }
}
