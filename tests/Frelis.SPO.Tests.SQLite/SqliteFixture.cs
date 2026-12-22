using Frelis.SPO.Tests.Conformance;
using static Frelis.SPO.Abstractions.Providers.SpoCapability;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>Runs the conformance suite on SQLite: every test gets its own temp file database.</summary>
[ConformanceProviderCapabilities(AtomicSaveChanges, Savepoints, TransactionIsolation, RowLocks,
    TenantPolicy, RowPolicy, FieldPolicy)]
public sealed class SqliteFixture : ProviderFixture
{
    public override ProviderDatabase CreateDatabase() => new SqliteDatabase();
}
