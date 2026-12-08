using System.Collections.Concurrent;
using System.Diagnostics;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.SQLite.Schema;
using Frelis.SPO.Provider.SQLite.Sql;

namespace Frelis.SPO.Provider.SQLite.Data;

// The run-record table and cross-instance update lock of update scripts (D-187, cards P1.F9.7 and P1.F9.7b).
internal sealed partial class SqliteSpoConnection
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> UpdateSemaphores = new(StringComparer.Ordinal);
    private static readonly TimeSpan UpdateLockTimeout = TimeSpan.FromSeconds(30);

    public bool UpdateTableExists(SchemaTable table)
    {
        using var transaction = connection.BeginTransaction(deferred: true);
        return SqliteSchemaInitializer.TableNames(connection, transaction, SqliteDialect.Instance).Contains(table.Name);
    }

    public void EnsureUpdateTable(SchemaTable table)
    {
        var dialect = SqliteDialect.Instance;
        // The write lock first, so a second process that wants the same table waits and then finds it.
        using var transaction = connection.BeginTransaction(deferred: false);
        if (!SqliteSchemaInitializer.TableNames(connection, transaction, dialect).Contains(table.Name))
            SqliteSchemaInitializer.Execute(connection, transaction, dialect.RenderCreateTable(table), Trace);
        transaction.Commit();
    }

    public IDisposable AcquireUpdateLock(SchemaTable table)
    {
        var dataSource = connection.DataSource;
        var isFile = !string.IsNullOrEmpty(dataSource)
            && !string.Equals(dataSource, ":memory:", StringComparison.OrdinalIgnoreCase)
            && !dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase);

        var key = (isFile ? Path.GetFullPath(dataSource) : connection.ConnectionString) + "|" + table.Name;
        var semaphore = UpdateSemaphores.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
        var deadline = Stopwatch.StartNew();
        if (!semaphore.Wait(UpdateLockTimeout))
            throw new SpoMigrationRunException(SpoMigrationRunKind.LockNotAcquired);

        FileStream? lockFile = null;
        if (isFile)
        {
            var lockPath = Path.GetFullPath(dataSource) + "." + table.Name + ".lock";
            while (true)
            {
                try
                {
                    // Delete as part of releasing the exclusive handle so an updater never unlinks a renewed lock.
                    lockFile = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                        bufferSize: 1, options: FileOptions.DeleteOnClose);
                    break;
                }
                catch (IOException ex)
                {
                    if (deadline.Elapsed >= UpdateLockTimeout)
                    {
                        semaphore.Release();
                        throw new SpoMigrationRunException(SpoMigrationRunKind.LockNotAcquired, innerException: ex);
                    }
                    Thread.Sleep(25);
                }
                catch
                {
                    semaphore.Release();
                    throw;
                }
            }
        }

        return new SqliteUpdateLock(semaphore, lockFile);
    }

    private sealed class SqliteUpdateLock(SemaphoreSlim semaphore, FileStream? lockFile) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) != 0)
                return;
            try
            {
                lockFile?.Dispose();
            }
            finally
            {
                semaphore.Release();
            }
        }
    }
}
