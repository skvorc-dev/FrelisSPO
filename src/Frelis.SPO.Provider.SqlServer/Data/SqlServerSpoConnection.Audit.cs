using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Provider.SqlServer.Schema;

namespace Frelis.SPO.Provider.SqlServer.Data;

internal sealed partial class SqlServerSpoConnection : IAuditLockConnection
{
    public async ValueTask AcquireSealLockAsync(bool async, ISpoTransaction transaction, Guid tenantId, CancellationToken cancellationToken)
    {
        using var cmd = Connection.CreateCommand();
        cmd.Transaction = ((SqlServerSpoTransaction)transaction).Inner;
        cmd.CommandText = "DECLARE @result int; EXEC @result = sp_getapplock @Resource = @r, @LockMode = 'Exclusive', @LockOwner = 'Transaction', " +
            "@LockTimeout = 30000; SELECT @result";
        cmd.Parameters.AddWithValue("@r", "frankenspo:audit:seal:" + tenantId.ToString("D"));
        var result = Convert.ToInt32(
            async ? await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) : cmd.ExecuteScalar(),
            System.Globalization.CultureInfo.InvariantCulture);
        // sp_getapplock reports a lock it did not get by its result, not by an error; going on would let two sealers write one chain.
        if (result == -3)
            throw new SpoDeadlockException();
        if (result < 0)
            throw new SpoLockTimeoutException();
    }

    public async ValueTask EnableAuditPurgeAsync(bool async, ISpoTransaction transaction, CancellationToken cancellationToken)
    {
        var own = (SqlServerSpoTransaction)transaction;
        using var cmd = Connection.CreateCommand();
        cmd.Transaction = own.Inner;
        cmd.CommandText = SqlServerAuditGuard.EnablePurge;
        // Noted first: the session value does not roll back with the transaction, so its end always clears it.
        own.AuditPurgeEnabled = true;
        if (async)
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        else
            cmd.ExecuteNonQuery();
    }
}
