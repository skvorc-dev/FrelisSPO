using Microsoft.Data.Sqlite;

namespace Frelis.SPO.Provider.SQLite.Data;

/// <summary>One physical connection of a <see cref="SqliteConnectionPool"/> with its prepared-command cache.</summary>
internal sealed class SqlitePooledConnection(SqliteConnectionPool pool, SqliteConnection connection)
{
    internal const int MaxCommands = 64;
    internal const int MaxCommandTextLength = 2048;
    internal const int MaxCachedValueLength = 8 * 1024;

    private readonly Dictionary<string, SqliteCachedCommand> commands = new(StringComparer.Ordinal);
    private bool closed;

    internal SqliteConnection Connection => connection;

    /// <summary>The creation time of the database file when this connection was opened; a changed one means the file was replaced.</summary>
    internal DateTime FileCreated { get; init; }

    /// <summary>Prepared insert, update and multi-row insert commands with their row writers, kept by table or plan across transactions.</summary>
    internal Dictionary<SqliteRowTable, SqlitePreparedInsert> Inserts { get; } = new(ReferenceEqualityComparer.Instance);

    internal Dictionary<SqliteRowUpdatePlan, SqlitePreparedUpdate> Updates { get; } = new(ReferenceEqualityComparer.Instance);

    internal Dictionary<(SqliteRowTable Table, int Rows), SqlitePreparedInsertBatch> InsertBatches { get; } = new(SqliteSpoTransaction.InsertBatchKeyComparer.Instance);

    internal const int MaxRowCommands = 64;

    /// <summary>
    /// A transaction ended: the row commands lose their transaction and their values (a big value must not stay in an idle connection);
    /// past <see cref="MaxRowCommands"/> they are all disposed, so a changing set of shapes cannot grow the cache.
    /// </summary>
    internal void EndRowCommands()
    {
        if (Inserts.Count + Updates.Count + InsertBatches.Count > MaxRowCommands)
        {
            DisposeRowCommands();
            return;
        }
        foreach (var entry in Inserts.Values)
            Reset(entry.Command);
        foreach (var entry in Updates.Values)
            Reset(entry.Command);
        foreach (var entry in InsertBatches.Values)
            Reset(entry.Command);
    }

    private static void Reset(SqliteCommand command)
    {
        command.Transaction = null;
        for (var i = 0; i < command.Parameters.Count; i++)
            command.Parameters[i].Value = null;
    }

    private void DisposeRowCommands()
    {
        foreach (var entry in Inserts.Values)
            entry.Command.Dispose();
        foreach (var entry in Updates.Values)
            entry.Command.Dispose();
        foreach (var entry in InsertBatches.Values)
            entry.Command.Dispose();
        Inserts.Clear();
        Updates.Clear();
        InsertBatches.Clear();
    }

    /// <summary>The number of commands in the cache, for the tests.</summary>
    internal int CachedCount => commands.Count;

    // SQLitePCL refuses sqlite3_next_stmt unless it is enabled on the handle; IsClean walks the statements to find a running one.
    internal void EnableStatementWalk() => connection.Handle?.enable_sqlite3_next_stmt(true);

    /// <summary>The command timeout the connection was opened with; a lock wait changes it, and a rent restores it.</summary>
    internal int DefaultTimeout { get; } = connection.DefaultTimeout;

    /// <summary>The collation version of the provider this connection was last brought up to date with.</summary>
    internal int CollationVersion { get; set; }

    /// <summary>True while a cached command's statements must not be torn down: set when the connection is closing.</summary>
    internal bool Closing => closed;

    /// <summary>Set by the ObjectSpace's connection when it set <c>query_only</c> and has not seen it switched off again.</summary>
    internal bool QueryOnlyOn { get; set; }

    /// <summary>
    /// Leases a command for <paramref name="text"/>: the cached one when it is free, otherwise a new one (cached when there is room).
    /// The caller's Dispose gives a cached command back. Parameters are set by position, so the text decides the markers.
    /// </summary>
    internal SqliteCommand Lease(string text, SqliteTransaction? transaction, IReadOnlyList<object?> values, Func<int, string> marker)
    {
        if (text.Length <= MaxCommandTextLength)
        {
            if (commands.TryGetValue(text, out var cached))
            {
                if (!cached.InUse && cached.Parameters.Count == values.Count)
                {
                    cached.InUse = true;
                    cached.LastUse = ++useCounter;
                    cached.Transaction = transaction;
                    for (var i = 0; i < values.Count; i++)
                        cached.Parameters[i].Value = values[i] ?? DBNull.Value;
                    return cached;
                }
            }
            else
            {
                if (commands.Count >= MaxCommands && !EvictOne())
                    return Fresh(text, transaction, values, marker);
                var created = new SqliteCachedCommand(this) { Connection = connection, CommandText = text, InUse = true, LastUse = ++useCounter };
                created.Transaction = transaction;
                AddParameters(created, values, marker);
                commands[text] = created;
                return created;
            }
        }
        return Fresh(text, transaction, values, marker);
    }

    private long useCounter;

    private SqliteCommand Fresh(string text, SqliteTransaction? transaction, IReadOnlyList<object?> values, Func<int, string> marker)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = text;
        AddParameters(command, values, marker);
        return command;
    }

    private static void AddParameters(SqliteCommand command, IReadOnlyList<object?> values, Func<int, string> marker)
    {
        for (var i = 0; i < values.Count; i++)
            command.Parameters.AddWithValue(marker(i), values[i]);
    }

    private bool EvictOne()
    {
        SqliteCachedCommand? oldest = null;
        foreach (var candidate in commands.Values)
        {
            if (!candidate.InUse && (oldest is null || candidate.LastUse < oldest.LastUse))
                oldest = candidate;
        }
        if (oldest is null)
            return false;
        commands.Remove(oldest.CommandText);
        oldest.Retire();
        return true;
    }

    /// <summary>Called from a cached command's Dispose: true when it stays in the cache.</summary>
    internal bool TryKeep(SqliteCachedCommand command)
    {
        if (closed || command.Retired || command.HasOpenReader)
            return false;
        for (var i = 0; i < command.Parameters.Count; i++)
        {
            // A statement keeps a native copy of its bindings: a big value would stay resident in an idle connection.
            if (command.Parameters[i].Value is string { Length: > MaxCachedValueLength } or byte[] { Length: > MaxCachedValueLength })
            {
                commands.Remove(command.CommandText);
                command.Retire();
                return false;
            }
        }
        command.Transaction = null;
        for (var i = 0; i < command.Parameters.Count; i++)
            command.Parameters[i].Value = null;
        command.InUse = false;
        return true;
    }

    /// <summary>
    /// True when nothing of the last user is left on the connection: no transaction, no running statement, no command still leased,
    /// <c>query_only</c> off.
    /// </summary>
    internal bool IsClean()
    {
        if (closed || QueryOnlyOn || connection.State != System.Data.ConnectionState.Open)
            return false;
        foreach (var command in commands.Values)
        {
            if (command.InUse)
                return false;
        }
        var handle = connection.Handle;
        if (handle is null || SQLitePCL.raw.sqlite3_get_autocommit(handle) == 0)
            return false;
        for (var statement = SQLitePCL.raw.sqlite3_next_stmt(handle, null); statement is not null; statement = SQLitePCL.raw.sqlite3_next_stmt(handle, statement))
        {
            if (SQLitePCL.raw.sqlite3_stmt_busy(statement) != 0)
                return false;
        }
        return true;
    }

    internal void Return(bool poisoned) => pool.Return(this, poisoned);

    /// <summary>Disposes the cached commands, then the connection, which closes the database handle.</summary>
    internal void Close()
    {
        if (closed)
            return;
        closed = true;
        foreach (var command in commands.Values)
            command.Retire();
        commands.Clear();
        DisposeRowCommands();
        connection.Dispose();
    }
}

/// <summary>A command that stays prepared in its connection's cache when its user disposes it.</summary>
internal sealed class SqliteCachedCommand(SqlitePooledConnection owner) : SqliteCommand
{
    internal bool InUse { get; set; }

    internal long LastUse { get; set; }

    internal bool Retired { get; private set; }

    private System.Data.Common.DbDataReader? lastReader;

    internal bool HasOpenReader => lastReader is { IsClosed: false };

    protected override System.Data.Common.DbDataReader ExecuteDbDataReader(System.Data.CommandBehavior behavior) =>
        lastReader = base.ExecuteDbDataReader(behavior);

    /// <summary>Really disposes the command: the cache dropped it.</summary>
    internal void Retire()
    {
        Retired = true;
        base.Dispose(true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !Retired && owner.TryKeep(this))
            return;
        Retired = true;
        base.Dispose(disposing);
    }
}
