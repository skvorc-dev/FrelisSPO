using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>Uses a non-UTC session for the physical column type cases.</summary>
public sealed class PostgreSqlExistingColumnFixture : ProviderFixture
{
    internal const string SessionTimeZone = "Pacific/Auckland";

    /// <inheritdoc />
    public override ProviderDatabase CreateDatabase() => new PostgreSqlDatabase(SessionTimeZone);
}
