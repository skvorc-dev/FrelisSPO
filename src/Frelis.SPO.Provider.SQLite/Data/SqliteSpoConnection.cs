using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Migrations;
using Frelis.SPO.Provider.SQLite.Resources;
using Frelis.SPO.Provider.SQLite.Schema;
using Frelis.SPO.Provider.SQLite.Sql;

namespace Frelis.SPO.Provider.SQLite.Data;

/// <summary>Row access on one SQLite connection.</summary>
/// <remarks>
/// SQL text comes from <see cref="SqlRenderer"/> through <see cref="SqliteDialect"/>, from identifiers the dialect validates; every value and the key are parameters.
/// The driver has no truly asynchronous I/O, so each async member checks cancellation and then runs its sync twin.
/// </remarks>
internal sealed partial class SqliteSpoConnection(SqliteConnection connection) : ISpoConnection, Frelis.SPO.Core.Data.IRawReadConnection, Frelis.SPO.Core.Data.IBulkConnection, Frelis.SPO.Core.Data.IRawWriteConnection, ISqlDialectProvider, IMigrationRepairConnection, IMigrationStateConnection, IMigrationReplayConnection, IUpdateTableConnection, ISpoSchemaToken, ISpoTracedConnection, IReferrerProbeConnection, IApplicationTransactionConnection, IRowLockConnection, IExistingColumnConnection
{
    /// <summary>The trace of this connection, set by the model (P1.F5.9); null without one, and then a statement pays one null check.</summary>
    public SpoTraceScope? Trace { get; set; }

    // A writing statement: the rows it affected are the trace's row count.
    private int ExecuteWrite(SqliteCommand command, string? table = null)
    {
        var traced = Trace?.Start(command);
        try
        {
            var affected = command.ExecuteNonQuery();
            traced?.Finish(affected);
            return affected;
        }
        catch (Exception ex) when (Fail(ex) || SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (SqliteException ex) when (IsQueryOverflow(ex))
        {
            throw SpoValueException.ProviderValueOutOfRange(table, ex);
        }
    }

    // A statement that returns one value (a count, an existence check): one row read.
    private object? ExecuteValue(SqliteCommand command, string? table = null)
    {
        var traced = Trace?.Start(command);
        try
        {
            var value = command.ExecuteScalar();
            traced?.FirstRow();
            traced?.Finish(1);
            return value;
        }
        catch (Exception ex) when (Fail(ex) || SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (SqliteException ex) when (IsQueryOverflow(ex))
        {
            throw SpoValueException.ProviderValueOutOfRange(table, ex);
        }
    }

    // Migrations switch foreign key enforcement off and on outside a transaction: such a connection is not reused.
    public MigrationDatabaseState ReadMigrationState(SchemaModel model)
    {
        poisoned = true;
        return SqliteMigrationRunner.ReadState(connection, model);
    }

    public void RepairChecksum(SchemaModel model, string stream, long version)
    {
        poisoned = true;
        SqliteMigrationRunner.RepairChecksum(connection, model, stream, version);
    }

    public void ReplayMigrations(SchemaModel model)
    {
        poisoned = true;
        SqliteMigrationRunner.Replay(connection, model);
    }

    internal static readonly SqlRenderer Renderer = new(SqliteDialect.Instance, SqliteValueConverter.ToStored);

    public ISqlDialect Dialect => SqliteDialect.Instance;

    private SqliteSpoTransaction? _current;

    /// <summary>False when the connection is the application's (CONN-01): disposing this wrapper then closes nothing.</summary>
    internal bool OwnsConnection { get; init; } = true;

    /// <summary>The application's open transaction, if it passed one; reads and saves join it and never commit it.</summary>
    internal SqliteTransaction? ApplicationTransaction { get; init; }

    private SqliteTransaction? CurrentInner => _current?.Inner ?? ApplicationTransaction;

    internal SqliteCommitHooks? CommitHooks { get; init; }

    /// <summary>True when the ObjectSpace writes inside the application's own transaction: a block is then a savepoint in it (D-59, D-86).</summary>
    public bool InApplicationTransaction => ApplicationTransaction is not null;

    private int ownSavepoints;

    /// <summary>The next savepoint of this wrapper on the application's transaction: depth 0, so it never meets a block's savepoint (D-86).</summary>
    internal SpoSavepoint NextOwnSavepoint() => new(0, ++ownSavepoints);

    internal void TransactionEnded(SqliteSpoTransaction transaction)
    {
        if (ReferenceEquals(_current, transaction))
            _current = null;
    }

    // The database file's full path, as SQLite resolved it; no statement runs. No identity, so the full check at every open: an
    // in-memory or temporary database (SQLite reports no file name, also for a named in-memory database shared between connections),
    // and a CreateOrCheck inside the application's transaction, whose new tables are gone again if the application rolls back.
    public string? DatabaseIdentity(SpoSchemaMode mode)
    {
        if (ApplicationTransaction is not null && mode == SpoSchemaMode.CreateOrCheck)
            return null;
        var file = connection.DataSource;
        return string.IsNullOrEmpty(file) ? null : file;
    }

    // Direct and application-owned memory opens keep the full check. A data-layer lease keeps its physical database alive.
    public bool UsesSchemaTokenByDefault =>
        Pooled is not null && OwnsConnection && ApplicationTransaction is null && string.IsNullOrEmpty(connection.DataSource);

    // File tokens are read only when the model checks at every open (D-117, opt-in since D-122). The file's full path, SQLite's schema_version (raised
    // on every schema change by any connection or tool) and a hash of what
    // sqlite_schema holds for the model's tables and views. The version alone does not identify the content: a file replaced by a restore or
    // a redeploy can have the same path and the same version with other tables. One statement reads all three.
    // A pooled memory lease also has a token when the catalog covers all the checks. RequireCurrent and Migrate still read the
    // migration history rows, which the catalog cannot describe.
    public string? ReadSchemaToken(SchemaModel model, SpoSchemaMode mode)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (mode is not (SpoSchemaMode.CreateOrCheck or SpoSchemaMode.CheckOnly))
            return null;
        var file = connection.DataSource;
        if (string.IsNullOrEmpty(file))
            return UsesSchemaTokenByDefault && !HasVersionedCollations(model) ? ReadMemorySchemaToken() : null;
        // A direct PRAGMA statement: the table-valued pragma_* functions can be shadowed by a user table or view of the same name.
        // Without a schema version there is no evidence, so no token and the full check runs.
        if (ReadMainSchemaVersion() is not { } version)
            return null;
        using var command = connection.CreateCommand();
        command.Transaction = CurrentInner;
        command.CommandText = SchemaTokenSql;
        using var reader = command.ExecuteReader();
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        while (reader.Read())
        {
            if (reader.IsDBNull(0) || !IsModelTable(model, reader.GetString(0)))
                continue;
            // Name and definition, each with its length, so two rows cannot run into each other.
            Append(hash, reader.GetString(0));
            Append(hash, reader.IsDBNull(1) ? string.Empty : reader.GetString(1));
        }

        Span<byte> digest = stackalloc byte[32];
        hash.GetHashAndReset(digest);
        return string.Concat(file, "|", version.ToString(System.Globalization.CultureInfo.InvariantCulture), "|", Convert.ToHexString(digest));
    }

    // PRAGMA main.schema_version as a statement of its own. Exactly one non-null integer row is accepted; anything else is no evidence.
    private long? ReadMainSchemaVersion()
    {
        using var command = connection.CreateCommand();
        command.Transaction = CurrentInner;
        command.CommandText = "PRAGMA main.schema_version";
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.IsDBNull(0))
            return null;
        long version;
        try { version = reader.GetInt64(0); }
        catch (InvalidCastException) { return null; }
        return reader.Read() ? null : version;
    }

    // True when TEMP objects or an attached database exist, or when the database list cannot be read as expected.
    private bool HasTempOrAttachedSchema()
    {
        using (var command = connection.CreateCommand())
        {
            command.Transaction = CurrentInner;
            command.CommandText = "SELECT EXISTS(SELECT 1 FROM main.sqlite_schema WHERE 0) OR EXISTS(SELECT 1 FROM sqlite_temp_schema)";
            if (command.ExecuteScalar() is not long temp || temp != 0)
                return true;
        }

        using var list = connection.CreateCommand();
        list.Transaction = CurrentInner;
        list.CommandText = "PRAGMA database_list";
        using var reader = list.ExecuteReader();
        var sawMain = false;
        while (reader.Read())
        {
            if (reader.FieldCount < 2 || reader.IsDBNull(1))
                return true;
            var name = reader.GetString(1);
            if (string.Equals(name, "main", StringComparison.Ordinal))
                sawMain = true;
            else if (!string.Equals(name, "temp", StringComparison.Ordinal))
                return true;
        }

        return !sawMain;
    }

    private static bool HasVersionedCollations(SchemaModel model) =>
        model.Tables.Any(static table => table.Columns.Any(
            static column => column is { StorageType: SpoStorageType.String, Collation: not null }));

    // A replaced native handle receives a new token even if the driver reuses the same managed connection.
    private static readonly ConditionalWeakTable<SQLitePCL.sqlite3, string> MemoryIdentities = new();

    private string? ReadMemorySchemaToken()
    {
        if (connection.Handle is not { } handle)
            return null;

        // Keep the full check when TEMP objects or attached schemas can affect name resolution. The version and the database list
        // are direct PRAGMA statements, because the table-valued pragma_* functions can be shadowed by a user table or view.
        // Missing or unexpected evidence gives no token.
        if (HasTempOrAttachedSchema() || ReadMainSchemaVersion() is not { } version)
            return null;
        using var command = connection.CreateCommand();
        command.Transaction = CurrentInner;
        // Include index definitions as well as tables and views so a reset schema_version cannot hide DDL.
        command.CommandText = "SELECT type, name, rootpage, sql FROM main.sqlite_schema WHERE type IN ('table', 'index', 'view') ORDER BY type, name";
        using var reader = command.ExecuteReader();
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        Span<byte> page = stackalloc byte[sizeof(long)];
        while (reader.Read())
        {
            Append(hash, reader.GetString(0));
            Append(hash, reader.GetString(1));
            System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(page, reader.IsDBNull(2) ? -1 : reader.GetInt64(2));
            hash.AppendData(page);
            Append(hash, reader.IsDBNull(3) ? string.Empty : reader.GetString(3));
        }

        Span<byte> digest = stackalloc byte[32];
        hash.GetHashAndReset(digest);
        var identity = MemoryIdentities.GetValue(handle, static _ => "sqlite-memory:" + SpoGuid.NewVersion7().ToString("N"));
        return string.Concat(identity, "|", version.ToString(System.Globalization.CultureInfo.InvariantCulture), "|", Convert.ToHexString(digest));
    }

    // Every table and view row of sqlite_schema; the schema version is read apart as a PRAGMA statement. The views
    // take part because the check compares them (card P1.F19.5b): a replaced file with the same version and tables but another view is checked again.
    private const string SchemaTokenSql =
        "SELECT name, sql FROM main.sqlite_schema WHERE type IN ('table', 'view') ORDER BY name";

    // SQLite compares table and view names without regard to ASCII case.
    private static bool IsModelTable(SchemaModel model, string name)
    {
        var tables = model.Tables;
        for (var i = 0; i < tables.Count; i++)
            if (string.Equals(tables[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return true;
        var views = model.ViewsToCheck;
        for (var i = 0; i < views.Count; i++)
            if (string.Equals(views[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static void Append(System.Security.Cryptography.IncrementalHash hash, string text)
    {
        Span<byte> length = stackalloc byte[sizeof(int)];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(length, text.Length);
        hash.AppendData(length);
        hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(text.AsSpan()));
    }

    public Frelis.SPO.Core.Schema.ExistingColumnMap? ExistingColumns { get; set; }
    public object? RowBindingIdentity => ExistingColumns is { IsEmpty: false } ? ExistingColumns : null;

    private Frelis.SPO.Core.Sql.SqlRenderer? existingRenderer;

    private Frelis.SPO.Core.Sql.SqlRenderer ActiveRenderer => ExistingColumns is { IsEmpty: false } columns
        ? existingRenderer ??= Renderer.WithExistingColumns(columns)
        : Renderer;

    private SchemaColumn BoundColumn(SchemaTable table, SchemaColumn column, int ordinal = -1) =>
        ExistingColumns?.Bind(table, column, ordinal) ?? column;


    private Frelis.SPO.Core.Schema.ExistingColumnMap? BeginColumnCheck(SpoSchemaMode mode)
    {
        existingRenderer = null;
        return ExistingColumns = mode is SpoSchemaMode.CheckOnly or SpoSchemaMode.Migrate or SpoSchemaMode.RequireCurrent
            ? new Frelis.SPO.Core.Schema.ExistingColumnMap() : null;
    }

    public void EnsureSchema(SchemaModel model, SpoSchemaMode mode)
    {
        ArgumentNullException.ThrowIfNull(model);
        // The model rules first: an index SQLite cannot use creates nothing (SPO1121).
        Frelis.SPO.Core.Schema.SchemaIndexCheck.RequireIndexable(model, SqliteDialect.Instance, "SQLite");
        SqliteSchemaInitializer.EnsureSchema(connection, model, mode, ApplicationTransaction, Trace, BeginColumnCheck(mode));
    }

    public Task EnsureSchemaAsync(SchemaModel model, SpoSchemaMode mode, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureSchema(model, mode);
        return Task.CompletedTask;
    }

    // D-86: SQLite has no row locks. A transaction FrankenSPO opens holds the database write lock from its start, which is stronger
    // than a shared or an exclusive row lock, so the read is the plain one and a wait has nothing to wait for.
    public IReadOnlyList<object?>? ReadRowLocked(SchemaTable table, SpoKeyValue key, Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode mode, Frelis.SPO.Abstractions.ObjectSpace.SpoLockWait wait) =>
        ReadRow(table, key);

    public Task<IReadOnlyList<object?>?> ReadRowLockedAsync(SchemaTable table, SpoKeyValue key, Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode mode, Frelis.SPO.Abstractions.ObjectSpace.SpoLockWait wait, CancellationToken cancellationToken) =>
        ReadRowAsync(table, key, cancellationToken);

    public ISpoTransaction BeginTransaction() => Begin(null);

    public Task<ISpoTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(BeginTransaction());
    }

    // Every SQLite transaction is serializable (one writer at a time), so each level asked for is given. The application's own
    // transaction is running already and cannot be given a level.
    public ISpoTransaction BeginTransaction(SpoTransactionStart start) =>
        start.Isolation is not null && ApplicationTransaction is not null
            ? throw new SpoCapabilityMissingException(SpoCapability.TransactionIsolation, "SQLite")
            : Begin(start.LockWait);

    public Task<ISpoTransaction> BeginTransactionAsync(SpoTransactionStart start, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(BeginTransaction(start));
    }

    private SqliteSpoTransaction Begin(TimeSpan? lockWait)
    {
        LastSaveCommandCount = 0;
        SqliteSpoTransaction transaction;
        if (ApplicationTransaction is { } application)
            transaction = SqliteSpoTransaction.BeginSavepoint(application, this); // the application began its transaction; nothing waits here
        else if (lockWait is { } wait)
            transaction = new SqliteSpoTransaction(BeginWithin(wait), this);
        else
            transaction = new SqliteSpoTransaction(connection.BeginTransaction(), this);
        _current = transaction;
        return transaction;
    }

    private const int UnknownBusyTimeout = -1;
    private int busyTimeout = UnknownBusyTimeout; // what this wrapper last set on the connection, in milliseconds

    // D-86: the driver's BeginTransaction() runs BEGIN IMMEDIATE, so the write lock is taken here and a save that reads before it
    // writes cannot fail half-way on a lock. The wait for that lock is SQLite's busy timeout. Behind it the driver has a retry loop
    // of its own, bounded by the command timeout in whole seconds (0 would mean "for ever"): with the command timeout at the whole
    // seconds of the wait, the loop ends at its first check. So the wait is exact from one second up, and one second below that.
    private SqliteTransaction BeginWithin(TimeSpan lockWait)
    {
        var milliseconds = (int)Math.Max(1000d, Math.Min(lockWait.TotalMilliseconds, int.MaxValue));
        var commandTimeout = connection.DefaultTimeout;
        var previous = OwnsConnection ? UnknownBusyTimeout : ReadBusyTimeout();
        SetBusyTimeout(milliseconds);
        connection.DefaultTimeout = milliseconds / 1000;
        try
        {
            return connection.BeginTransaction();
        }
        finally
        {
            connection.DefaultTimeout = commandTimeout;
            // The application's connection gets its own busy timeout back.
            if (previous != UnknownBusyTimeout)
                SetBusyTimeout(previous);
        }
    }

    private void SetBusyTimeout(int milliseconds)
    {
        if (busyTimeout == milliseconds)
            return;
        // No statement: the value goes straight to the database handle.
        SQLitePCL.raw.sqlite3_busy_timeout(connection.Handle, milliseconds);
        busyTimeout = milliseconds;
    }

    private int ReadBusyTimeout()
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA busy_timeout";
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    public IReadOnlyList<object?>? ReadRow(SchemaTable table, SpoKeyValue key)
    {
        ArgumentNullException.ThrowIfNull(table);
        using var command = Command(CurrentInner, ActiveRenderer.ReadRow(table, StoredKey(table, key)));
        var traced = Trace?.Start(command);
        try
        {
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                traced?.Finish(0);
                return null;
            }
            traced?.FirstRow();
            var row = new object?[table.Columns.Count];
            for (var i = 0; i < row.Length; i++)
                row[i] = SqliteValueConverter.FromStored(BoundColumn(table, table.Columns[i], i), table.Name, reader, i);
            traced?.Finish(1);
            return row;
        }
        catch (Exception ex) when (Fail(ex) || SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (SqliteException ex) when (IsQueryOverflow(ex))
        {
            throw SpoValueException.ProviderValueOutOfRange(table.Name, ex);
        }
    }

    public Task<IReadOnlyList<object?>?> ReadRowAsync(SchemaTable table, SpoKeyValue key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ReadRow(table, key));
    }

    public IReadOnlyList<IReadOnlyList<object?>> Query(SpoQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        using var command = Command(CurrentInner, ActiveRenderer.Select(query));
        var columns = ActiveRenderer.BoundSelectedColumns(query);
        var traced = Trace?.Start(command);
        try
        {
            using var reader = command.ExecuteReader();
            var rows = new List<IReadOnlyList<object?>>();
            while (reader.Read())
            {
                if (rows.Count == 0)
                    traced?.FirstRow();
                var row = new object?[columns.Count];
                for (var i = 0; i < row.Length; i++)
                    row[i] = SqliteValueConverter.FromStored(columns[i], query.Table.Name, reader, i);
                rows.Add(row);
            }
            traced?.Finish(rows.Count);
            return rows;
        }
        catch (Exception ex) when (Fail(ex) || SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (SqliteException ex) when (IsQueryOverflow(ex))
        {
            throw SpoValueException.ProviderValueOutOfRange(query.Table.Name, ex);
        }
        catch (SqliteException ex) when (query.Grouping is not null && ex.SqliteErrorCode == 1 && ex.Message.Contains("integer overflow", StringComparison.OrdinalIgnoreCase))
        {
            // A grouped SUM fails on overflow in SQLite where LINQ's Sum throws OverflowException (G-01).
            throw new OverflowException(ex.Message, ex);
        }
    }

    public Task<IReadOnlyList<IReadOnlyList<object?>>> QueryAsync(SpoQuery query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Query(query));
    }

    // Card P1.F18.6a: the statement runs when the stream is first read; rows are converted one at a time, so memory stays flat. The
    // command and the reader live until the sequence is disposed, which also finishes the trace.
    public IEnumerable<IReadOnlyList<object?>> Stream(SpoQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var command = Command(CurrentInner, ActiveRenderer.Select(query));
        var columns = ActiveRenderer.BoundSelectedColumns(query);
        var traced = Trace?.Start(command);
        SqliteDataReader reader;
        try
        {
            reader = command.ExecuteReader();
        }
        catch (Exception ex) when (Fail(ex) || SpoTraceCommand.Failed(traced, ex))
        {
            command.Dispose();
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (SqliteException ex) when (IsQueryOverflow(ex))
        {
            command.Dispose();
            throw SpoValueException.ProviderValueOutOfRange(query.Table.Name, ex);
        }
        return Rows(command, reader, columns, query.Table.Name, traced);
    }

    private static IEnumerable<IReadOnlyList<object?>> Rows(SqliteCommand command, SqliteDataReader reader, IReadOnlyList<SchemaColumn> columns, string table, SpoTraceCommand? traced)
    {
        var count = 0;
        try
        {
            while (Next(reader, table))
            {
                if (count++ == 0)
                    traced?.FirstRow();
                yield return ReadStreamedRow(reader, columns, table);
            }
        }
        finally
        {
            reader.Dispose();
            command.Dispose();
            traced?.Finish(count);
        }
    }

    public async IAsyncEnumerable<IReadOnlyList<object?>> StreamAsync(SpoQuery query, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(query);
        var command = Command(CurrentInner, ActiveRenderer.Select(query));
        var columns = ActiveRenderer.BoundSelectedColumns(query);
        var traced = Trace?.Start(command);
        var count = 0;
        SqliteDataReader? reader = null;
        try
        {
            try
            {
                reader = command.ExecuteReader();
            }
            catch (Exception ex) when (Fail(ex) || SpoTraceCommand.Failed(traced, ex))
            {
                throw; // never reached: the filter only reports and lets the exception pass
            }
            catch (SqliteException ex) when (IsQueryOverflow(ex))
            {
                throw SpoValueException.ProviderValueOutOfRange(query.Table.Name, ex);
            }
            while (await NextAsync(reader, query.Table.Name, cancellationToken).ConfigureAwait(false))
            {
                if (count++ == 0)
                    traced?.FirstRow();
                yield return ReadStreamedRow(reader, columns, query.Table.Name);
            }
        }
        finally
        {
            if (reader is not null)
            {
                await reader.DisposeAsync().ConfigureAwait(false);
                traced?.Finish(count);
            }
            await command.DisposeAsync().ConfigureAwait(false);
        }
    }

    // A row of a stream is computed when it is read, so the range check of the arithmetic can fail in the middle of one (#557).
    private static bool Next(SqliteDataReader reader, string table)
    {
        try
        {
            return reader.Read();
        }
        catch (SqliteException ex) when (IsQueryOverflow(ex))
        {
            throw SpoValueException.ProviderValueOutOfRange(table, ex);
        }
    }

    private static async Task<bool> NextAsync(SqliteDataReader reader, string table, CancellationToken cancellationToken)
    {
        try
        {
            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException ex) when (IsQueryOverflow(ex))
        {
            throw SpoValueException.ProviderValueOutOfRange(table, ex);
        }
    }

    private static object?[] ReadStreamedRow(SqliteDataReader reader, IReadOnlyList<SchemaColumn> columns, string table)
    {
        var row = new object?[columns.Count];
        for (var i = 0; i < row.Length; i++)
            row[i] = SqliteValueConverter.FromStored(columns[i], table, reader, i);
        return row;
    }

    public bool EnforcesReadOnly => true;

    private void Pragma(string text)
    {
        using var command = connection.CreateCommand();
        command.Transaction = CurrentInner;
        command.CommandText = text;
        command.ExecuteNonQuery();
    }

    public Task<IReadOnlyList<object?[]>> QueryRawAsync(bool async, IReadOnlyList<Frelis.SPO.Core.Sql.RawPart> parts,
        Func<IReadOnlyList<string>, IReadOnlyList<SchemaColumn>> columns, int? maxRows, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // The database refuses every write while query_only is on, whatever the statement hides (a function, a CTE, SELECT INTO); it is
        // switched off again whatever happens, so the connection is writable for the next call.
        poisoned = true; // application SQL may ATTACH, create temp tables or set PRAGMAs: this connection is not reused
        Pragma("PRAGMA query_only = ON");
        if (Pooled is not null)
            Pooled.QueryOnlyOn = true;
        try
        {
            return Task.FromResult(QueryRawReadOnly(parts, columns, maxRows));
        }
        finally
        {
            Pragma("PRAGMA query_only = OFF");
            if (Pooled is not null)
                Pooled.QueryOnlyOn = false;
        }
    }

    private IReadOnlyList<object?[]> QueryRawReadOnly(IReadOnlyList<Frelis.SPO.Core.Sql.RawPart> parts, Func<IReadOnlyList<string>, IReadOnlyList<SchemaColumn>> columns, int? maxRows)
    {
        using var command = Command(CurrentInner, ActiveRenderer.Raw(parts), cache: false);
        var traced = Trace?.Start(command);
        try
        {
            using var reader = command.ExecuteReader();
            var cols = columns([.. Enumerable.Range(0, reader.FieldCount).Select(reader.GetName)]);
            var rows = new List<object?[]>();
            while ((maxRows is null || rows.Count < maxRows) && reader.Read())
            {
                if (rows.Count == 0)
                    traced?.FirstRow();
                var row = new object?[cols.Count];
                for (var i = 0; i < row.Length; i++)
                {
                    var ordinal = i;
                    var incoming = reader.IsDBNull(ordinal) ? typeof(DBNull) : reader.GetValue(ordinal).GetType();
                    row[i] = Frelis.SPO.Core.Data.RawResult.Read(cols[i], incoming, () => SqliteValueConverter.FromStored(cols[ordinal], "raw", reader, ordinal));
                }
                rows.Add(row);
            }
            traced?.Finish(rows.Count);
            return rows;
        }
        catch (Exception ex) when (Fail(ex) || SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
    }

    public long Count(SpoQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        using var command = Command(CurrentInner, ActiveRenderer.Count(query));
        return Convert.ToInt64(ExecuteValue(command, query.Table.Name), System.Globalization.CultureInfo.InvariantCulture);
    }

    public Task<long> CountAsync(SpoQuery query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Count(query));
    }

    public object? Aggregate(SpoQuery query, SpoAggregate aggregate, string column)
    {
        ArgumentNullException.ThrowIfNull(query);
        using var command = Command(CurrentInner, ActiveRenderer.Aggregate(query, aggregate, column, out var schema));
        var traced = Trace?.Start(command);
        try
        {
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                traced?.Finish(0);
                return null;
            }
            traced?.FirstRow();
            object? result;
            if (reader.IsDBNull(0))
            {
                // A NULL over values that are there is a sum or average that is not a number (#557).
                result = schema.StorageType == SpoStorageType.Double && aggregate is SpoAggregate.Sum or SpoAggregate.Average && reader.GetInt64(1) > 0
                    ? double.NaN : null;
            }
            else if (schema.StorageType == SpoStorageType.Decimal && aggregate is SpoAggregate.Sum or SpoAggregate.Average)
            {
                // A scaled integer sums exactly; the average is that sum over the count, as decimal (D-67).
                var sum = DecimalStorage.FromScaledInteger(schema, reader.GetInt64(0));
                result = aggregate == SpoAggregate.Sum ? sum : DecimalStorage.Average(sum, reader.GetInt64(1));
            }
            else
            {
                // Min and Max come back in the column's own stored form, so they are read as that column; Sum and Average are numbers.
                result = aggregate is SpoAggregate.Min or SpoAggregate.Max
                    ? SqliteValueConverter.FromStored(schema, query.Table.Name, reader, 0)
                    : reader.GetValue(0);
            }
            traced?.Finish(1);
            return result;
        }
        catch (Exception ex) when (Fail(ex) || SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (SqliteException ex) when (IsQueryOverflow(ex))
        {
            throw SpoValueException.ProviderValueOutOfRange(query.Table.Name, ex);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 1 && ex.Message.Contains("integer overflow", StringComparison.OrdinalIgnoreCase))
        {
            // SQLite's integer SUM fails on overflow, where LINQ's Sum throws OverflowException (S-05b1).
            throw new OverflowException(ex.Message, ex);
        }
    }

    public Task<object?> AggregateAsync(SpoQuery query, SpoAggregate aggregate, string column, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Aggregate(query, aggregate, column));
    }

    public ValueTask<int> ProbeAsync(bool async, IReadOnlyList<(SchemaTable Table, SpoPredicate Where)> probes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var command = Command(CurrentInner, ActiveRenderer.Probe(probes));
        return ValueTask.FromResult(Convert.ToInt32(ExecuteValue(command, probes[0].Table.Name), System.Globalization.CultureInfo.InvariantCulture));
    }

    public bool Any(SpoQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        using var command = Command(CurrentInner, ActiveRenderer.Exists(query));
        return Convert.ToInt64(ExecuteValue(command, query.Table.Name), System.Globalization.CultureInfo.InvariantCulture) != 0;
    }

    public Task<bool> AnyAsync(SpoQuery query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Any(query));
    }

    public IReadOnlyList<object?> Insert(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count != table.Columns.Count)
            throw new ArgumentException(SqliteMessages.ValueCountMismatch(table.Name, table.Columns.Count, values.Count), nameof(values));

        // Convert everything first so a rejected value writes nothing.
        var stored = new object[values.Count];
        for (var i = 0; i < stored.Length; i++)
            stored[i] = SqliteValueConverter.ToStored(BoundColumn(table, table.Columns[i], i), values[i], table.Name);

        using var command = Command(((SqliteSpoTransaction)transaction).Inner, ActiveRenderer.Insert(table, stored));
        if (table.Columns.Any(static c => c.IsGenerated))
            return ExecuteReturning(command, table);
        ExecuteWrite(command);
        return [];
    }

    // D-135, card P1.F20.2a: an insert that returns the columns the database generated (RETURNING), one row, in schema column order.
    private IReadOnlyList<object?> ExecuteReturning(SqliteCommand command, SchemaTable table)
    {
        var traced = Trace?.Start(command);
        try
        {
            using var reader = command.ExecuteReader();
            if (!reader.Read())
                throw new InvalidOperationException($"The insert into '{table.Name}' returned no row.");
            traced?.FirstRow();
            var generated = table.Columns.Where(static c => c.IsGenerated).Select((column, i) => SqliteValueConverter.FromStored(BoundColumn(table, column), table.Name, reader, i)).ToArray();
            reader.Close(); // completes the statement, so an error it ends with is raised here
            traced?.Finish(1);
            return generated;
        }
        catch (Exception ex) when (Fail(ex) || SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
    }

    public Task<IReadOnlyList<object?>> InsertAsync(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Insert(transaction, table, values));
    }

    public int Update(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(changes);
        var storedKey = StoredKey(table, key);
        var version = StoredVersion(table, versionColumn, expectedVersion);
        if (changes.Count == 0)
            return 0;

        var assignments = new (SchemaColumn Column, object Value)[changes.Count];
        for (var i = 0; i < changes.Count; i++)
        {
            var column = FindColumn(table, changes[i].Column)
                ?? throw new ArgumentException(SqliteMessages.UnknownColumn(table.Name, changes[i].Column), nameof(changes));
            assignments[i] = (column, SqliteValueConverter.ToStored(BoundColumn(table, column), changes[i].Value, table.Name));
        }

        // Without a version column the row is matched by key alone (an entity without versioning, D-77, D-110).
        using var command = Command(((SqliteSpoTransaction)transaction).Inner, ActiveRenderer.Update(table, assignments, storedKey, version));
        return ExecuteWrite(command);
    }

    public Task<int> UpdateAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Update(transaction, table, key, changes, versionColumn, expectedVersion));
    }

    // The version column must be one of this table's columns; its name comes from the entity metadata.
    private static (SchemaColumn Column, object Value)? StoredVersion(SchemaTable table, string? versionColumn, long? expectedVersion)
    {
        if (versionColumn is null)
            return null;
        var column = FindColumn(table, versionColumn)
            ?? throw new ArgumentException(SqliteMessages.UnknownColumn(table.Name, versionColumn), nameof(versionColumn));
        return (column, SqliteValueConverter.ToStored(column, expectedVersion, table.Name));
    }

    public int ExecuteBulk(ISpoTransaction transaction, Frelis.SPO.Core.Sql.BulkCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var affected = 0;
        foreach (var statement in ActiveRenderer.Bulk(command))
        {
            using var sql = Command(((SqliteSpoTransaction)transaction).Inner, statement);
            try
            {
                affected = ExecuteWrite(sql, command.Table.Name); // the main statement is the last one
            }
            catch (SqliteException ex) when (IsIntegerOverflow(ex))
            {
                throw SpoValueException.ProviderValueOutOfRange(command.Table.Name, ex);
            }
        }
        return affected;
    }

    // What the range check of a set statement raises (SqliteDialect.CheckedBulkValue), or that of the arithmetic in its filter.
    private static bool IsIntegerOverflow(SqliteException ex) =>
        IsQueryOverflow(ex) || (ex.SqliteErrorCode == 1 && ex.Message.Contains("integer overflow", StringComparison.OrdinalIgnoreCase));

    // What the range check of integer arithmetic in a query raises (SqliteDialect.CheckedValue, #557), and nothing else does.
    private static bool IsQueryOverflow(SqliteException ex) =>
        ex.SqliteErrorCode == 1 && ex.Message.Contains(Sql.SqliteDialect.OverflowMarker, StringComparison.Ordinal);

    public Task<int> ExecuteBulkAsync(ISpoTransaction transaction, Frelis.SPO.Core.Sql.BulkCommand command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ExecuteBulk(transaction, command));
    }

    public Frelis.SPO.Core.Sql.BulkOutcome ExecuteBulkReturning(ISpoTransaction transaction, Frelis.SPO.Core.Sql.BulkCommand command, int keep)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Returning);
        var statements = ActiveRenderer.Bulk(command);
        var columns = command.Returning.Select(name => command.Table.Columns.First(c => string.Equals(c.Name, name, StringComparison.Ordinal))).ToList();
        for (var i = 0; i < statements.Count - 1; i++)
        {
            using var before = Command(((SqliteSpoTransaction)transaction).Inner, statements[i]);
            ExecuteWrite(before, command.Table.Name);
        }
        using var sql = Command(((SqliteSpoTransaction)transaction).Inner, statements[^1]);
        var traced = Trace?.Start(sql);
        try
        {
            using var reader = sql.ExecuteReader();
            var rows = new List<object?[]>();
            var affected = 0;
            while (reader.Read())
            {
                affected++;
                if (rows.Count >= keep)
                    continue;
                var row = new object?[columns.Count];
                for (var i = 0; i < row.Length; i++)
                    row[i] = SqliteValueConverter.FromStored(columns[i], command.Table.Name, reader, i);
                rows.Add(row);
            }
            traced?.Finish(affected);
            return new Frelis.SPO.Core.Sql.BulkOutcome(affected, rows);
        }
        catch (Exception ex) when (Fail(ex) || SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (SqliteException ex) when (IsIntegerOverflow(ex))
        {
            throw SpoValueException.ProviderValueOutOfRange(command.Table.Name, ex);
        }
    }

    public Task<Frelis.SPO.Core.Sql.BulkOutcome> ExecuteBulkReturningAsync(ISpoTransaction transaction, Frelis.SPO.Core.Sql.BulkCommand command, int keep, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ExecuteBulkReturning(transaction, command, keep));
    }

    public int ExecuteRaw(ISpoTransaction transaction, IReadOnlyList<Frelis.SPO.Core.Sql.RawPart> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        using var command = Command(((SqliteSpoTransaction)transaction).Inner, ActiveRenderer.Raw(parts), cache: false);
        return ExecuteWrite(command);
    }

    public Task<int> ExecuteRawAsync(ISpoTransaction transaction, IReadOnlyList<Frelis.SPO.Core.Sql.RawPart> parts, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ExecuteRaw(transaction, parts));
    }

    public int Delete(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn = null, long? expectedVersion = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        var storedKey = StoredKey(table, key);
        var version = StoredVersion(table, versionColumn, expectedVersion);
        // Without a version column the row is matched by key alone; with one, a row whose version moved on is not deleted (D-52).
        using var command = Command(((SqliteSpoTransaction)transaction).Inner, ActiveRenderer.Delete(table, storedKey, version));
        return ExecuteWrite(command);
    }

    public Task<int> DeleteAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Delete(transaction, table, key, versionColumn, expectedVersion));
    }

    // D-87: one statement on the counter table; the entity id, the field number, the series key, the series values and the count
    // are parameters, in their stored forms.
    public long TakeNumbers(ISpoTransaction transaction, SpoNumberRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (counters, table) = (request.Counters, request.Table);
        // In tenant and company mode the counter table starts with the tenant and company columns (D-88); the renderer binds them itself.
        var at = (counters.TenantColumn is null ? 0 : 1) + (counters.CompanyColumn is null ? 0 : 1);
        (SchemaColumn Column, object Value)[] key =
        [
            (counters.Columns[at + 0], SqliteValueConverter.ToStored(counters.Columns[at + 0], request.EntityId, counters.Name)),
            (counters.Columns[at + 1], SqliteValueConverter.ToStored(counters.Columns[at + 1], request.FieldNumber, counters.Name)),
            (counters.Columns[at + 2], SqliteValueConverter.ToStored(counters.Columns[at + 2], request.SeriesKey, counters.Name)),
        ];
        var number = FindColumn(table, request.NumberColumn) ?? throw new ArgumentException(SqliteMessages.UnknownColumn(table.Name, request.NumberColumn), nameof(request));
        var series = new (SchemaColumn Column, object Value)[request.Series.Count];
        for (var i = 0; i < series.Length; i++)
        {
            var column = FindColumn(table, request.Series[i].Column)
                ?? throw new ArgumentException(SqliteMessages.UnknownColumn(table.Name, request.Series[i].Column), nameof(request));
            series[i] = (column, SqliteValueConverter.ToStored(column, request.Series[i].Value, table.Name));
        }
        using var command = Command(((SqliteSpoTransaction)transaction).Inner, ActiveRenderer.TakeNumbers(counters, key, counters.Columns[at + 3], (long)request.Count, table, number, series,
            request.Floor > 0 ? request.Floor : null, request.Exact, request.Tenant, request.Company));
        // Setting a counter that is already at or past the number changes no row: 0.
        return ExecuteValue(command) is { } value and not DBNull ? Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture) : 0;
    }

    public Task<long> TakeNumbersAsync(ISpoTransaction transaction, SpoNumberRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(TakeNumbers(transaction, request));
    }

    public void Dispose()
    {
        try
        {
            _current?.Dispose();
        }
        catch
        {
            poisoned = true;
            throw;
        }
        finally
        {
            if (OwnsConnection)
            {
                if (Pooled is not null)
                    Pooled.Return(poisoned);
                else
                    connection.Dispose();
            }
        }
    }

    /// <summary>The pooled connection this wrapper rents; null for a connection of its own or the application's (CONN-01), which never enter a pool.</summary>
    internal SqlitePooledConnection? Pooled { get; init; }

    // A connection that saw any failure, or ran raw SQL or migrations, is closed instead of going back to the pool.
    private bool poisoned;

    internal void MarkPoisoned() => poisoned = true;

    private bool Fail(Exception ex)
    {
        poisoned = true;
        return false;
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    // The key columns in key order with their stored values; the key must hold one value per column. Names come from the schema, never from the key.
    private (SchemaColumn Column, object Value)[] StoredKey(SchemaTable table, SpoKeyValue key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (table.PrimaryKey.Count == 0)
            throw new InvalidOperationException(SqliteMessages.KeyColumnRequired(table.Name));
        if (key.Count != table.PrimaryKey.Count)
            throw new ArgumentException(SqliteMessages.KeyValueCountMismatch(table.Name, table.PrimaryKey.Count, key.Count), nameof(key));
        var stored = new (SchemaColumn Column, object Value)[key.Count];
        for (var i = 0; i < stored.Length; i++)
        {
            var column = BoundColumn(table, FindColumn(table, table.PrimaryKey[i])!);
            stored[i] = (column, SqliteValueConverter.ToStored(column, key.Values[i], table.Name));
        }
        return stored;
    }

    private static SchemaColumn? FindColumn(SchemaTable table, string name)
    {
        var columns = table.Columns;
        for (var i = 0; i < columns.Count; i++)
        {
            if (string.Equals(columns[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return columns[i];
        }
        return null;
    }

    private SqliteCommand Command(SqliteTransaction? transaction, SqlStatement statement, bool cache = true)
    {
        if (!cache)
            poisoned = true; // only application SQL (raw) is not cached: this connection is not reused
        if (cache && Pooled is not null)
        {
            var leased = Pooled.Lease(statement.Text, transaction, statement.Parameters, SqliteDialect.Instance.ParameterMarker);
            ParameterField.Bind(leased, statement.ParameterFields);
            return leased;
        }
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = statement.Text;
        for (var i = 0; i < statement.Parameters.Count; i++)
            command.Parameters.AddWithValue(SqliteDialect.Instance.ParameterMarker(i), statement.Parameters[i]);
        ParameterField.Bind(command, statement.ParameterFields);
        return command;
    }
}
