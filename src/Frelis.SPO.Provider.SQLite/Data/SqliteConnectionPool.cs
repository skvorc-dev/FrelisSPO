using Microsoft.Data.Sqlite;

namespace Frelis.SPO.Provider.SQLite.Data;

/// <summary>
/// A small pool of ready connections of one data layer: opened, collations registered, connection hook run, with a bounded cache of
/// prepared commands that outlives the ObjectSpace (audit finding 6).
/// </summary>
/// <remarks>
/// The driver's own pool drops prepared statements and removes collations when a connection returns to it, so physical connections here
/// are opened with <c>Pooling=False</c> and kept open by this class. A connection goes back only when it is clean (see
/// <see cref="SqlitePooledConnection.IsClean"/>); every other connection is closed. Disposing the pool closes every idle connection, so a
/// database file can be deleted after the layer is disposed. Idle connections have no age limit: a layer that is never disposed keeps at
/// most <see cref="MaxIdle"/> connections open.
/// </remarks>
internal sealed class SqliteConnectionPool(SqliteProvider provider, string connectionString) : IDisposable
{
    internal const int MaxIdle = 8;

    private readonly Stack<SqlitePooledConnection> idle = new();
    private readonly object gate = new();
    private readonly string physicalConnectionString = new SqliteConnectionStringBuilder(connectionString) { Pooling = false }.ToString();
    // The file of the database, to see that an idle connection is still on it: a connection kept open on a deleted or replaced file would go on
    // serving the old content. A new file has a new creation time (a file replaced by being written in place keeps it: the application clears
    // the pools before it restores a file).
    private readonly string? databaseFile = DatabaseFileOf(connectionString);
    private bool disposed;

    private static string? DatabaseFileOf(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        var file = builder.DataSource;
        return builder.Mode == SqliteOpenMode.Memory || string.IsNullOrEmpty(file) || file == ":memory:"
            || file.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || file.Contains("mode=memory", StringComparison.OrdinalIgnoreCase)
            ? null
            : file;
    }

    /// <summary>Takes a ready connection, or opens a new one; settings are asserted again on every rent.</summary>
    internal SqlitePooledConnection Rent()
    {
        SqlitePooledConnection? pooled = null;
        lock (gate)
        {
            if (idle.Count > 0)
                pooled = idle.Pop();
        }
        if (pooled is not null && databaseFile is not null && pooled.FileCreated != File.GetCreationTimeUtc(databaseFile))
        {
            // The file was deleted or replaced by another one: every idle connection is on the old one.
            pooled.Close();
            CloseIdle();
            pooled = null;
        }
        if (pooled is not null && pooled.Connection.State != System.Data.ConnectionState.Open)
        {
            pooled.Close();
            pooled = null;
        }
        pooled ??= new SqlitePooledConnection(this, provider.OpenPhysical(connectionString, physicalConnectionString))
        {
            FileCreated = databaseFile is null ? default : File.GetCreationTimeUtc(databaseFile),
        };
        try
        {
            pooled.EnableStatementWalk();
            provider.AssertRentSettings(pooled);
        }
        catch
        {
            pooled.Close();
            throw;
        }
        return pooled;
    }

    /// <summary>Takes a connection back if it is clean and there is room; otherwise closes it.</summary>
    internal void Return(SqlitePooledConnection pooled, bool poisoned)
    {
        if (!poisoned && pooled.IsClean())
        {
            lock (gate)
            {
                if (!disposed && idle.Count < MaxIdle)
                {
                    idle.Push(pooled);
                    return;
                }
            }
        }
        pooled.Close();
    }

    /// <summary>The number of idle connections, for the tests.</summary>
    internal int IdleCount
    {
        get
        {
            lock (gate)
                return idle.Count;
        }
    }

    public void Dispose()
    {
        lock (gate)
            disposed = true;
        CloseIdle();
    }

    private void CloseIdle()
    {
        SqlitePooledConnection[] closing;
        lock (gate)
        {
            closing = [.. idle];
            idle.Clear();
        }
        foreach (var pooled in closing)
            pooled.Close();
    }
}
