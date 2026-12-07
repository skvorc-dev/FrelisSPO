using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>Gives each test its own <see cref="SqlServerDatabase"/>: a schema of its own in the database this run created.</summary>
public sealed class SqlServerFixture : ProviderFixture
{
    public override SqlServerDatabase CreateDatabase() => new();

    public override SqlServerDatabase CreateSecondDatabase(ProviderDatabase first) => new((SqlServerDatabase)first);
}
