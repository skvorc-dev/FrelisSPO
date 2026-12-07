using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>Runs the conformance suite on PostgreSQL: every test gets its own schema, dropped afterwards.</summary>
public sealed class PostgreSqlFixture : ProviderFixture
{
    public override ProviderDatabase CreateDatabase() => new PostgreSqlDatabase();
}
