using Frelis.SPO.Tests.Conformance;
using static Frelis.SPO.Abstractions.Providers.SpoCapability;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>Runs the conformance suite on PostgreSQL: every test gets its own schema, dropped afterwards.</summary>
[ConformanceProviderCapabilities(AtomicSaveChanges, Savepoints, TransactionIsolation, RowLocks,
    TenantPolicy, RowPolicy, FieldPolicy, Schemas)]
public sealed class PostgreSqlFixture : ProviderFixture
{
    public override ProviderDatabase CreateDatabase() => new PostgreSqlDatabase();
}
