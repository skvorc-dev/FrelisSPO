using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

internal sealed partial class PostgreSqlSpoConnection : IAuditLockConnection
{
    public async ValueTask AcquireSealLockAsync(bool async, ISpoTransaction transaction, Guid tenantId, CancellationToken cancellationToken)
    {
        var lockKey = ComputeAdvisoryLockKey(tenantId);
        using var cmd = Connection.CreateCommand();
        cmd.Transaction = ((PostgreSqlSpoTransaction)transaction).Inner;
        cmd.CommandText = "SELECT pg_advisory_xact_lock(@k)";
        cmd.Parameters.AddWithValue("@k", lockKey);
        if (async)
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        else
            cmd.ExecuteNonQuery();
    }

    public async ValueTask EnableAuditPurgeAsync(bool async, ISpoTransaction transaction, CancellationToken cancellationToken)
    {
        var own = (PostgreSqlSpoTransaction)transaction;
        using var cmd = Connection.CreateCommand();
        cmd.Transaction = own.Inner;
        cmd.CommandText = "SET LOCAL spo.audit_purge = 'on'";
        own.AuditPurgeEnabled = true;
        if (async)
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        else
            cmd.ExecuteNonQuery();
    }

    private static long ComputeAdvisoryLockKey(Guid tenantId)
    {
        var bytes = Encoding.UTF8.GetBytes("frelis-spo:audit:seal:" + tenantId.ToString("D"));
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(bytes, hash);
        return BinaryPrimitives.ReadInt64BigEndian(hash);
    }
}
