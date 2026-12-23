using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.SqlServer.Migrations;
using Frelis.SPO.Provider.SqlServer.Schema;

namespace Frelis.SPO.Provider.SqlServer.Data;

// The run-record table and cross-instance session application lock of update scripts (D-187, cards P1.F9.7 and P1.F9.7b).
internal sealed partial class SqlServerSpoConnection
{
    public bool UpdateTableExists(SchemaTable table) =>
        SqlServerSchemaInitializer.RetryCatalogReadAsync(async: false, canRetry: true, _ =>
        {
            using var transaction = Connection.BeginTransaction();
            return Task.FromResult(SqlServerSchemaInitializer.TableNames(provider.Dialect, Connection, transaction).Contains(table.Name));
        }, default).GetAwaiter().GetResult();

    public void EnsureUpdateTable(SchemaTable table)
    {
        try
        {
            SqlServerSchemaInitializer.EnsureTable(provider.Dialect, Connection, table);
        }
        catch (Exception) when (UpdateTableExists(table))
        {
            // Another process created it between the check and the statement: the table is as wanted.
        }
    }

    // Update scripts may run for a while, so an instance that starts meanwhile waits longer than for a schema lock; the same on every provider.
    private static readonly TimeSpan UpdateLockTimeout = TimeSpan.FromSeconds(30);

    public IDisposable AcquireUpdateLock(SchemaTable table)
    {
        var resource = SqlServerMigrationRunner.LockName(provider.Dialect, "updates:" + table.Name);
        using var cmd = Connection.CreateCommand();
        cmd.CommandText =
            "DECLARE @spo_result int; " +
            "EXEC @spo_result = sp_getapplock @Resource = @resource, @LockMode = N'Exclusive', @LockOwner = N'Session', @LockTimeout = @timeout; " +
            "SELECT @spo_result";
        cmd.Parameters.Add(new SqlParameter("@resource", System.Data.SqlDbType.NVarChar, 255) { Value = resource });
        cmd.Parameters.Add(new SqlParameter("@timeout", System.Data.SqlDbType.Int) { Value = (int)UpdateLockTimeout.TotalMilliseconds });
        cmd.CommandTimeout = (int)UpdateLockTimeout.TotalSeconds + 15; // the lock's own timeout answers first
        var result = Convert.ToInt32(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        if (result < 0)
            throw new SpoMigrationRunException(SpoMigrationRunKind.LockNotAcquired);
        return new SqlServerUpdateLock(Connection, resource);
    }

    private sealed class SqlServerUpdateLock(SqlConnection connection, string resource) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) != 0)
                return;
            try
            {
                if (connection.State == System.Data.ConnectionState.Open)
                {
                    using var cmd = connection.CreateCommand();
                    cmd.CommandText = "EXEC sp_releaseapplock @Resource = @resource, @LockOwner = N'Session'";
                    cmd.Parameters.Add(new SqlParameter("@resource", System.Data.SqlDbType.NVarChar, 255) { Value = resource });
                    cmd.ExecuteNonQuery();
                }
            }
            catch
            {
                // Session application locks are released automatically if the connection closes.
            }
        }
    }
}
