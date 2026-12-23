using Npgsql;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.PostgreSQL.Migrations;
using Frelis.SPO.Provider.PostgreSQL.Schema;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

// The run-record table and cross-instance session advisory lock of update scripts (D-187, cards P1.F9.7 and P1.F9.7b).
internal sealed partial class PostgreSqlSpoConnection
{
    public bool UpdateTableExists(SchemaTable table)
    {
        using var transaction = Connection.BeginTransaction();
        return PostgreSqlSchemaInitializer.TableNames(Connection, transaction).Contains(table.Name);
    }

    public void EnsureUpdateTable(SchemaTable table)
    {
        try
        {
            PostgreSqlSchemaInitializer.EnsureTable(Connection, table);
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
        var key = PostgreSqlMigrationRunner.LockKey(Connection, null, "updates:" + table.Name);
        var milliseconds = (int)UpdateLockTimeout.TotalMilliseconds;
        using (var setTimeout = Connection.CreateCommand())
        {
            setTimeout.CommandText = $"SET lock_timeout = '{milliseconds}ms'";
            setTimeout.ExecuteNonQuery();
        }
        try
        {
            using var lockCmd = Connection.CreateCommand();
            lockCmd.CommandText = "SELECT pg_advisory_lock($1)";
            lockCmd.CommandTimeout = (int)UpdateLockTimeout.TotalSeconds + 15; // the server's lock timeout answers first
            lockCmd.Parameters.Add(new NpgsqlParameter { Value = key });
            lockCmd.ExecuteNonQuery();
        }
        catch (PostgresException ex) when (ex.SqlState == "55P03")
        {
            throw new SpoMigrationRunException(SpoMigrationRunKind.LockNotAcquired, innerException: ex);
        }
        finally
        {
            try
            {
                using var resetTimeout = Connection.CreateCommand();
                resetTimeout.CommandText = "RESET lock_timeout";
                resetTimeout.ExecuteNonQuery();
            }
            catch
            {
                // Best-effort reset; the connection may already be broken.
            }
        }
        return new PostgreSqlUpdateLock(Connection, key);
    }

    private sealed class PostgreSqlUpdateLock(NpgsqlConnection connection, long key) : IDisposable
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
                    using var unlock = connection.CreateCommand();
                    unlock.CommandText = "SELECT pg_advisory_unlock($1)";
                    unlock.Parameters.Add(new NpgsqlParameter { Value = key });
                    unlock.ExecuteNonQuery();
                }
            }
            catch
            {
                // Session advisory locks are released automatically if the connection closes.
            }
        }
    }
}
