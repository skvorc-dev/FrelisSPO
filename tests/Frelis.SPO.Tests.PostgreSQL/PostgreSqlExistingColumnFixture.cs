using Frelis.SPO.Tests.Conformance;
using static Frelis.SPO.Abstractions.Providers.SpoCapability;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>Uses a non-UTC session for the physical column type cases.</summary>
[ConformanceProviderCapabilities(AtomicSaveChanges, Savepoints, TransactionIsolation, RowLocks,
    TenantPolicy, RowPolicy, FieldPolicy, Schemas)]
public sealed class PostgreSqlExistingColumnFixture : ProviderFixture
{
    internal const string SessionTimeZone = "Pacific/Auckland";

    /// <inheritdoc />
    public override ProviderDatabase CreateDatabase() => new PostgreSqlDatabase(SessionTimeZone);
}
