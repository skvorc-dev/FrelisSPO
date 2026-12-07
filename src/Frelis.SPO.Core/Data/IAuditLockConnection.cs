using Frelis.SPO.Abstractions.Providers;

namespace Frelis.SPO.Core.Data;

/// <summary>
/// Provider-specific transaction helpers for audit sealing and audited purge (D-92, cards P1.F15.10 and P1.F15.13):
/// per-chain transaction-scoped advisory/app lock for the sealer, and enabling the database's purge guard setting.
/// </summary>
internal interface IAuditLockConnection
{
    /// <summary>Acquires a transaction-scoped exclusive lock for sealing <paramref name="tenantId"/>'s audit chain.</summary>
    ValueTask AcquireSealLockAsync(bool async, ISpoTransaction transaction, Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Enables the transaction-local audit purge guard setting (e.g. PostgreSQL <c>spo.audit_purge = 'on'</c>).</summary>
    ValueTask EnableAuditPurgeAsync(bool async, ISpoTransaction transaction, CancellationToken cancellationToken);
}
