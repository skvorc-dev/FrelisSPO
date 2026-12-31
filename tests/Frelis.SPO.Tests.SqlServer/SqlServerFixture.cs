using Frelis.SPO.Tests.Conformance;
using static Frelis.SPO.Abstractions.Providers.SpoCapability;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>Gives each test its own <see cref="SqlServerDatabase"/>: a schema of its own in a database created for the run.</summary>
[ConformanceProviderCapabilities(AtomicSaveChanges, Savepoints, TransactionIsolation, RowLocks,
    TenantPolicy, RowPolicy, FieldPolicy)]
public sealed class SqlServerFixture : ProviderFixture
{
    public override SqlServerDatabase CreateDatabase() => new();

    public override SqlServerDatabase CreateSecondDatabase(ProviderDatabase first) => new((SqlServerDatabase)first);
}
