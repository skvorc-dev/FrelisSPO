using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>Runs the conformance suite on SQLite: every test gets its own temp file database.</summary>
public sealed class SqliteFixture : ProviderFixture
{
    public override ProviderDatabase CreateDatabase() => new SqliteDatabase();
}
