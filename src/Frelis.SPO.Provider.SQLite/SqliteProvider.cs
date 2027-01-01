using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Provider.SQLite.Data;
using Frelis.SPO.Provider.SQLite.Sql;
using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Provider.SQLite;

/// <summary>The SQLite provider: declares its capabilities and opens configured connections.</summary>
/// <remarks>
/// Every connection gets <c>foreign_keys=ON</c> and a busy timeout; file databases also get the WAL journal (D-34).
/// This does not implement persistence or ObjectSpace.
/// </remarks>
public sealed partial class SqliteProvider : ISpoProvider, Frelis.SPO.Core.Data.ISpoLayerDatabase, Frelis.SPO.Core.Migrations.IMigrationScriptProvider, Frelis.SPO.Core.Migrations.ITenantSwitchProvider,
    Frelis.SPO.Core.Migrations.ICompanySwitchProvider, Frelis.SPO.Core.Data.IDatabaseKeyProvider, Frelis.SPO.Core.Data.ILegacyColumnProvider, Frelis.SPO.Core.Data.IDatabaseValueProvider,
    Frelis.SPO.Core.Sql.ISqlDialectProvider, Frelis.SPO.Core.Sql.ISqlRendererProvider, Frelis.SPO.Core.Text.ITextCollationProvider
{
    // D-135: the generated key is the rowid, which exists only for a column that is the whole key of its table.
    bool Frelis.SPO.Core.Data.IDatabaseKeyProvider.GeneratesKeyInTenantMode => false;

    // The renderer without a connection, for ToSqlString: the one every connection of this provider uses (card P1.F18.8).
    Frelis.SPO.Core.Sql.SqlRenderer Frelis.SPO.Core.Sql.ISqlRendererProvider.Renderer => Data.SqliteSpoConnection.Renderer;

    // The dialect without a connection, for the checks at activation (card P1.F10.10): a global filter must render for this provider.
    Frelis.SPO.Core.Sql.ISqlDialect Frelis.SPO.Core.Sql.ISqlDialectProvider.Dialect => Sql.SqliteDialect.Instance;

    IReadOnlyList<string> Frelis.SPO.Core.Migrations.IMigrationScriptProvider.RenderScript(
        IReadOnlyList<Frelis.SPO.Abstractions.Migrations.SpoMigrationOperation> operations, string? tablePrefix) =>
        Migrations.SqliteMigrationScript.Render(operations, tablePrefix);

    private const int NotADatabaseError = 26; // SQLITE_NOTADB
    private const int CorruptError = 11; // SQLITE_CORRUPT
    private const int CannotOpenError = 14; // SQLITE_CANTOPEN
    private const int DbConfigEnableForeignKeys = 1002; // SQLITE_DBCONFIG_ENABLE_FKEY

    // File databases whose journal mode this process already set to WAL; the mode is stored in the file (card: SQLite open without PRAGMAs).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> WalSet = new(StringComparer.Ordinal);

    private static readonly IReadOnlySet<SpoCapability> Supported =
        new HashSet<SpoCapability>
        {
            SpoCapability.AtomicSaveChanges, SpoCapability.Savepoints, SpoCapability.TransactionIsolation, SpoCapability.RowLocks,
            // The tenant and company scope, the query filters and field access are rendered by the shared SQL renderer (card P1.F10.10).
            SpoCapability.TenantPolicy, SpoCapability.RowPolicy, SpoCapability.FieldPolicy,
        };

    private readonly Action<SqliteConnection>? connectionOpened;
    private readonly bool poolingEnabled = true;
    private readonly int busyTimeoutMilliseconds = SqliteProviderOptions.DefaultBusyTimeoutMilliseconds;
    private readonly SqliteSynchronousMode synchronous = SqliteSynchronousMode.Full;

    // D-154: the culture collations the models of this provider declared, by SQL name; registered on every connection opened after activation.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Frelis.SPO.Core.Text.TextCollation> collations = new(StringComparer.Ordinal);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<SqliteConnection, object> prepared = new();

    /// <summary>Creates a provider with the default <see cref="SqliteProviderOptions"/>.</summary>
    public SqliteProvider()
    {
    }

    /// <summary>Creates a provider with application-supplied settings.</summary>
    /// <param name="configure">Sets the pooling, timeout, durability and connection hook options.</param>
    /// <exception cref="ArgumentNullException"><paramref name="configure"/> is null.</exception>
    public SqliteProvider(Action<SqliteProviderOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new SqliteProviderOptions();
        configure(options);
        connectionOpened = options.ConnectionOpened;
        poolingEnabled = options.PoolConnections;
        busyTimeoutMilliseconds = options.BusyTimeoutMilliseconds;
        synchronous = options.SynchronousMode;
    }

    /// <summary>Test seam: says the process runs with invariant globalization for this provider only, to test the refusal (D-154).</summary>
    internal bool? InvariantGlobalizationForTest { get; set; }

    bool Frelis.SPO.Core.Text.ITextCollationProvider.InvariantGlobalization => InvariantGlobalizationForTest ?? Frelis.SPO.Core.Text.TextCollation.InvariantGlobalization;

    bool Frelis.SPO.Core.Text.ITextCollationProvider.HasDefaultCollations => true;

    void Frelis.SPO.Core.Text.ITextCollationProvider.Use(Frelis.SPO.Core.Text.TextCollation collation)
    {
        if (Text.SqliteText.Defaults?.Any(d => d.SqlName == collation.SqlName) != true)
        {
            if (collations.TryAdd(collation.SqlName, collation))
                Interlocked.Increment(ref collationVersion);
        }
    }

    /// <summary>Test seam: runs around the commit of every transaction to simulate a commit whose outcome is unknown.</summary>
    internal SqliteCommitHooks? CommitHooks { get; set; }

    /// <inheritdoc />
    public string Name => "SQLite";

    /// <inheritdoc />
    public IReadOnlySet<SpoCapability> Capabilities => Supported;

    /// <inheritdoc />
    public int MaxIdentifierLength => SqliteDialect.IdentifierLimit;

    /// <inheritdoc />
    public int MaxParameters => SqliteDialect.ParameterLimit;

    /// <inheritdoc />
    public bool HasConnectionSource => false;

    /// <inheritdoc />
    ISpoConnection ISpoProvider.Open() =>
        throw new InvalidOperationException("The SQLite provider requires a connection string.");

    /// <inheritdoc />
    ISpoConnection ISpoProvider.Open(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        if (layerPools.TryGetValue(connectionString, out var registration))
        {
            var pooled = registration.Pool.Rent();
            return new SqliteSpoConnection(pooled.Connection) { CommitHooks = CommitHooks, Pooled = pooled };
        }
        return new SqliteSpoConnection(Open(connectionString)) { CommitHooks = CommitHooks };
    }

    private sealed class PoolRegistration(SqliteConnectionPool pool)
    {
        public SqliteConnectionPool Pool { get; } = pool;

        public int References;
    }

    // One pool per layer connection string; layers that share a provider and a string share the pool, which closes with the last of them.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, PoolRegistration> layerPools = new(StringComparer.Ordinal);
    private readonly object layerPoolGate = new();

    // Bumped when a collation is declared, so a pooled connection that is older registers the new one on its next rent.
    private int collationVersion;

    IDisposable Frelis.SPO.Core.Data.ISpoLayerDatabase.OpenLayerPool(string connectionString)
    {
        if (!poolingEnabled || !new SqliteConnectionStringBuilder(connectionString).Pooling)
            return NoPool.Instance;
        lock (layerPoolGate)
        {
            if (!layerPools.TryGetValue(connectionString, out var registration))
            {
                registration = new PoolRegistration(new SqliteConnectionPool(this, connectionString));
                layerPools[connectionString] = registration;
            }
            registration.References++;
            return new PoolHandle(this, connectionString, registration);
        }
    }

    private sealed class NoPool : IDisposable
    {
        public static readonly NoPool Instance = new();

        public void Dispose()
        {
        }
    }

    private sealed class PoolHandle(SqliteProvider provider, string connectionString, PoolRegistration registration) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) != 0)
                return;
            lock (provider.layerPoolGate)
            {
                if (--registration.References > 0)
                    return;
                provider.layerPools.TryRemove(connectionString, out _);
            }
            registration.Pool.Dispose();
        }
    }

    /// <summary>The pool of a layer connection string, for the tests; null when there is none.</summary>
    internal SqliteConnectionPool? LayerPool(string connectionString) => layerPools.TryGetValue(connectionString, out var r) ? r.Pool : null;

    // Settings a rented connection gets again: the last user may have changed them (a busy timeout for a lock wait, a PRAGMA in raw SQL).
    internal void AssertRentSettings(SqlitePooledConnection pooled)
    {
        var connection = pooled.Connection;
        AssertHandleSettings(connection);
        connection.DefaultTimeout = pooled.DefaultTimeout;
        var version = Volatile.Read(ref collationVersion);
        if (pooled.CollationVersion != version)
        {
            Text.SqliteText.Register(connection, collations.Values);
            pooled.CollationVersion = version;
        }
    }

    private void AssertHandleSettings(SqliteConnection connection)
    {
        var handle = connection.Handle;
        var foreignKeysEnabled = OperatingSystem.IsBrowser()
            ? EnableBrowserForeignKeys(connection)
            : SQLitePCL.raw.sqlite3_db_config(handle, DbConfigEnableForeignKeys, 1, out var fkOn) == SQLitePCL.raw.SQLITE_OK && fkOn == 1;
        if (!foreignKeysEnabled)
            throw new InvalidOperationException("SQLite did not turn foreign key enforcement on.");
        if (SQLitePCL.raw.sqlite3_busy_timeout(handle, busyTimeoutMilliseconds) != SQLitePCL.raw.SQLITE_OK)
            throw new InvalidOperationException("SQLite did not accept the busy timeout.");
    }

    // WebAssembly does not expose the variadic sqlite3_db_config entry point.
    private static bool EnableBrowserForeignKeys(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys = ON";
        command.ExecuteNonQuery();
        command.CommandText = "PRAGMA foreign_keys";
        return command.ExecuteScalar() is 1L;
    }

    /// <summary>Opens a connection and applies the provider's settings.</summary>
    /// <param name="connectionString">A SQLite connection string; use <c>:memory:</c> or a temp file in tests.</param>
    public SqliteConnection Open(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return OpenPhysical(connectionString, connectionString);
    }

    // Opens one physical connection: <paramref name="openWith"/> is the string the driver gets (the pool turns the driver's pooling off).
    internal SqliteConnection OpenPhysical(string connectionString, string openWith)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        var fileExisted = IsFileDatabase(builder) && File.Exists(builder.DataSource);
        var file = CountedPath(builder);
        var connection = new SqliteConnection(openWith);
        var accessDenied = false;
        try
        {
            if (file is null)
            {
                connection.Open();
            }
            else
            {
                accessDenied = !SqliteOpenFiles.Enter(file, fileExisted && MayReadHeader(file) ? CheckMagic : null);
                try
                {
                    connection.Open();
                }
                catch
                {
                    SqliteOpenFiles.Leave(file);
                    throw;
                }

                SqliteOpenFiles.Follow(connection, file);
            }

            Text.SqliteText.Register(connection, collations.Values);
            RunConnectionHook(connection);
            // Assert foreign keys and the busy timeout on every open.
            AssertHandleSettings(connection);
            if (IsFileDatabase(builder))
            {
                // The WAL statement reads the file header, so a file that is not a database fails here (below). It runs once per file and
                // process; a later open runs no statement (the driver's own default is FULL, so the level only needs setting when it differs).
                var firstOpen = EnsureWal(connection, builder, fileExisted);
                if (firstOpen || synchronous == SqliteSynchronousMode.Normal)
                    Execute(connection, synchronous == SqliteSynchronousMode.Normal ? "PRAGMA synchronous = NORMAL" : "PRAGMA synchronous = FULL");
            }
            return connection;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is NotADatabaseError or CorruptError)
        {
            connection.Dispose();
            throw new SpoDatabaseFileException(
                ex.SqliteErrorCode == NotADatabaseError ? SpoDatabaseFileProblem.NotADatabase : SpoDatabaseFileProblem.Corrupt, ex);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == CannotOpenError && !accessDenied && IsFileDatabase(builder) && File.Exists(builder.DataSource))
        {
            // Card P1.F23.5b: the file is there and SQLite could not open it or a file beside it, as while a backup or a scanner holds it or a network
            // share is gone for a moment. A missing file or directory, and a file this process may not read, stay the driver's error: waiting cannot help.
            // Nothing was sent yet. The path is in no message.
            connection.Dispose();
            throw new SpoTransientException(ex, SpoTransientPhase.BeforeSend);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Prepares a connection the application opened (CONN-01): applies the connection hook once per connection object and makes sure foreign keys are
    /// enforced (D-34). It never opens or closes the connection and does not change journal mode or busy timeout.
    /// </summary>
    internal void PrepareApplicationConnection(SqliteConnection connection, SqliteTransaction? transaction)
    {
        if (prepared.TryAdd(connection, new object()))
        {
            if (connection.State == System.Data.ConnectionState.Open && CountedPath(new SqliteConnectionStringBuilder(connection.ConnectionString)) is { } file)
            {
                SqliteOpenFiles.Enter(file, null);
                SqliteOpenFiles.Follow(connection, file);
            }

            Text.SqliteText.Register(connection, collations.Values);
            RunConnectionHook(connection);
        }
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA foreign_keys";
        if (Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != 0)
            return;
        if (transaction is not null)
            throw new SpoApplicationConnectionException(SpoApplicationConnectionKind.SettingsNotApplied, Name);
        Execute(connection, "PRAGMA foreign_keys = ON");
    }

    // The hook runs before any Frelis SPO SQL. A failure becomes a coded exception that keeps the hook's exception (D-57).
    private void RunConnectionHook(SqliteConnection connection)
    {
        if (connectionOpened is null)
            return;
        try
        {
            connectionOpened(connection);
        }
        catch (Exception inner)
        {
            throw new SpoConnectionHookException(inner);
        }
    }

    // P1.F9.1b: a plain in-memory database is private to its connection, so the ObjectSpaces of a data layer would each see an empty one.
    // The layer gets a unique shared-cache name instead (UUIDv7) and keeps one anchor connection open: the database lives as long as
    // the factory. A shared-cache memory database the application named itself is used as written. A file database needs neither.
    string Frelis.SPO.Core.Data.ISpoLayerDatabase.PrepareLayerConnectionString(string connectionString, out bool needsAnchor)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        needsAnchor = !IsFileDatabase(builder);
        if (!needsAnchor
            || (builder.Mode == SqliteOpenMode.Memory && builder.Cache == SqliteCacheMode.Shared
                && !string.IsNullOrEmpty(builder.DataSource) && builder.DataSource != ":memory:"))
            return connectionString;
        builder.DataSource = "spo-" + SpoGuid.NewVersion7().ToString("N");
        builder.Mode = SqliteOpenMode.Memory;
        builder.Cache = SqliteCacheMode.Shared;
        return builder.ToString();
    }

    IDisposable Frelis.SPO.Core.Data.ISpoLayerDatabase.OpenAnchor(string connectionString)
    {
        var anchor = new SqliteConnection(connectionString);
        try
        {
            anchor.Open();
            return anchor;
        }
        catch
        {
            anchor.Dispose();
            throw;
        }
    }

    bool Frelis.SPO.Core.Data.ISpoLayerDatabase.PoolsModelOpens(string connectionString)
    {
        if (!poolingEnabled)
            return false;
        var builder = new SqliteConnectionStringBuilder(connectionString);
        return IsFileDatabase(builder) && builder.Pooling;
    }

    void Frelis.SPO.Core.Data.ISpoLayerDatabase.ReleaseLayerPool(string connectionString)
    {
        using var connection = new SqliteConnection(connectionString);
        SqliteConnection.ClearPool(connection);
    }

    private static bool IsFileDatabase(SqliteConnectionStringBuilder builder) =>
        builder.Mode != SqliteOpenMode.Memory
        && !string.IsNullOrEmpty(builder.DataSource)
        && builder.DataSource != ":memory:"
        && !builder.DataSource.Contains("mode=memory", StringComparison.OrdinalIgnoreCase);

    // WAL is stored in the database file, so one process sets it once per file; a file that did not exist at open is always set.
    private static bool EnsureWal(SqliteConnection connection, SqliteConnectionStringBuilder builder, bool fileExisted)
    {
        var path = builder.DataSource;
        if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            Execute(connection, "PRAGMA journal_mode = WAL");
            return true;
        }
        var key = Path.GetFullPath(path);
        if (fileExisted && WalSet.ContainsKey(key))
            return false;
        Execute(connection, "PRAGMA journal_mode = WAL");
        WalSet[key] = 0;
        return true;
    }

    // The path a file database's connections are counted under; null for a memory database and for a URI file name, which is not a path.
    private static string? CountedPath(SqliteConnectionStringBuilder builder) =>
        IsFileDatabase(builder) && !builder.DataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFullPath(builder.DataSource)
            : null;

    // Closing any handle of a file drops every POSIX lock this process holds on it, SQLite's own too (sqlite.org/howtocorrupt.html, 2.2): another
    // process could then take the database for unused and delete the WAL under an open connection. The header is therefore left to SQLite while
    // this provider has a connection open on the file (SqliteOpenFiles; a rollback-journal database shows no other sign) and while a
    // shared-memory file beside it says that some WAL connection may be open (SQLite removes it when the last one closes). A file that is not a
    // database still fails at the first statement.
    private static bool MayReadHeader(string path) => !File.Exists(path + "-shm");

    // A SQLite file starts with a 16-byte text; an empty file is a new database. The check reads the file, not the database, so it costs no
    // statement and nothing is created or changed when it fails.
    // False only when this process may not read the file at all.
    private static bool CheckMagic(string path)
    {
        var magic = "SQLite format 3\0"u8;
        Span<byte> head = stackalloc byte[16];
        int read;
        try
        {
            // A handle and a positioned read, not a FileStream: every open of a file database passes here, and a stream allocates a buffer of
            // 4 KB for these 16 bytes.
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            read = 0;
            while (read < head.Length && RandomAccess.Read(handle, head[read..], read) is var more and > 0)
                read += more;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex is not UnauthorizedAccessException; // the driver reports what is wrong with a file it cannot read
        }
        if (read > 0 && !head[..read].SequenceEqual(magic[..read]))
            throw new SpoDatabaseFileException(SpoDatabaseFileProblem.NotADatabase, null);
        return true;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
