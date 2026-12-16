using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace Frelis.SPO.Benchmarks.Comparison;

/// <summary>Database engine used for a comparison benchmark run (P1.F13.1a, P1.F13.2).</summary>
public enum ComparisonProvider
{
    Sqlite,
    PostgreSql,
    SqlServer
}

/// <summary>The 16 comparison scenarios defined in D-139 / P1.F13.1a.</summary>
public enum ComparisonScenario
{
    GetByKeyHit,
    GetByKeyMiss,
    List1,
    List10,
    List100,
    List1000,
    Projection,
    FilterOrderPage,
    Include10x10,
    Insert1,
    Insert100,
    Insert1000,
    Update1,
    Update100,
    Delete100,
    ColdStart
}

/// <summary>Unit-of-work lifecycle measured for a subject.</summary>
public enum SubjectLifecycle
{
    /// <summary>A fresh unit of work / context / ObjectSpace per operation.</summary>
    ShortLived,

    /// <summary>A single long-lived unit of work / context / ObjectSpace reused across operations.</summary>
    LongLived,

    /// <summary>No unit of work or identity map (for example raw ADO.NET or a micro-ORM).</summary>
    Stateless
}

/// <summary>Whether loaded entities are tracked for change detection.</summary>
public enum TrackingMode
{
    Tracked,
    Untracked
}

/// <summary>SQLite backing storage mode for a comparison database.</summary>
public enum SqliteStorageMode
{
    /// <summary>A SQLite file in a temporary directory (WAL mode).</summary>
    TempFile,

    /// <summary>A shared-cache in-memory SQLite database kept alive by a sentinel connection.</summary>
    InMemoryShared,

    /// <summary>A temporary SQLite WAL file with synchronous=NORMAL.</summary>
    TempFileNormal
}

/// <summary>Canonical row shape for <c>comp_orders</c> returned by every subject for verification.</summary>
public sealed record OrderRow(int Id, string Name, string Category, int Amount, int Priority)
{
    public OrderRow() : this(0, string.Empty, string.Empty, 0, 0) { }
}

/// <summary>Canonical row shape for <c>comp_order_lines</c> returned by every subject for verification.</summary>
public sealed record OrderLineRow(int Id, int OrderId, string Sku, int Quantity, int UnitPrice)
{
    public OrderLineRow() : this(0, 0, string.Empty, 0, 0) { }
}

/// <summary>Canonical projection shape for the <see cref="ComparisonScenario.Projection"/> scenario.</summary>
public sealed record OrderProjection(int Id, string Name, int Amount)
{
    public OrderProjection() : this(0, string.Empty, 0) { }
}

/// <summary>Canonical parent-with-children shape for the <see cref="ComparisonScenario.Include10x10"/> scenario.</summary>
public sealed record OrderWithLines(OrderRow Order, IReadOnlyList<OrderLineRow> Lines);

/// <summary>Snapshot of the database tables used by <see cref="CorrectnessCheck"/> after write scenarios.</summary>
public sealed record DatabaseSnapshot(IReadOnlyList<OrderRow> Orders, IReadOnlyList<OrderLineRow> Lines);

/// <summary>Identifies a prepared comparison database target (SQLite temp-file/in-memory, PostgreSQL, or SQL Server).</summary>
public sealed class DatabaseTarget : IDisposable
{
    private readonly SqliteConnection? keepAliveConnection;

    private DatabaseTarget(
        ComparisonProvider provider,
        SqliteStorageMode storageMode,
        string connectionString,
        string? filePath,
        SqliteConnection? keepAliveConnection)
    {
        Provider = provider;
        StorageMode = storageMode;
        ConnectionString = connectionString;
        FilePath = filePath;
        this.keepAliveConnection = keepAliveConnection;
    }

    public ComparisonProvider Provider { get; }

    public SqliteStorageMode StorageMode { get; }

    public string ConnectionString { get; }

    public string? FilePath { get; }

    public static DatabaseTarget Create(SqliteStorageMode storageMode) =>
        Create(ComparisonProvider.Sqlite, storageMode, null);

    public static DatabaseTarget Create(
        ComparisonProvider provider,
        SqliteStorageMode storageMode = SqliteStorageMode.TempFile,
        string? serverConnectionString = null)
    {
        if (provider == ComparisonProvider.PostgreSql)
        {
            var cs = !string.IsNullOrWhiteSpace(serverConnectionString)
                ? serverConnectionString
                : Environment.GetEnvironmentVariable("FRANKENSPO_PG_COMPARISON")
                    ?? Environment.GetEnvironmentVariable("FRANKENSPO_PG")
                    ?? throw new InvalidOperationException("PostgreSQL comparison requires FRANKENSPO_PG_COMPARISON or FRANKENSPO_PG environment variable.");
            return new DatabaseTarget(ComparisonProvider.PostgreSql, storageMode, cs, null, null);
        }

        if (provider == ComparisonProvider.SqlServer)
        {
            var cs = !string.IsNullOrWhiteSpace(serverConnectionString)
                ? serverConnectionString
                : Environment.GetEnvironmentVariable("FRANKENSPO_MSSQL_COMPARISON")
                    ?? Environment.GetEnvironmentVariable("FRANKENSPO_MSSQL")
                    ?? throw new InvalidOperationException("SQL Server comparison requires FRANKENSPO_MSSQL_COMPARISON or FRANKENSPO_MSSQL environment variable.");
            return new DatabaseTarget(ComparisonProvider.SqlServer, storageMode, cs, null, null);
        }

        if (storageMode == SqliteStorageMode.InMemoryShared)
        {
            var dbName = $"comp_mem_{Guid.NewGuid():N}";
            var connectionString = $"Data Source={dbName};Mode=Memory;Cache=Shared";
            var sentinel = new SqliteConnection(connectionString);
            sentinel.Open();
            return new DatabaseTarget(ComparisonProvider.Sqlite, storageMode, connectionString, null, sentinel);
        }

        var path = Path.Combine(Path.GetTempPath(), $"frankenspo_comp_{Guid.NewGuid():N}.db");
        var fileConnectionString = $"Data Source={path};Pooling=True";
        SqliteFileDurability.Register(path, storageMode);
        return new DatabaseTarget(ComparisonProvider.Sqlite, storageMode, fileConnectionString, path, null);
    }

    public DbConnection OpenConnection() => OpenConnection(Provider, ConnectionString);

    public static DbConnection OpenConnection(ComparisonProvider provider, string connectionString)
    {
        DbConnection connection = provider switch
        {
            ComparisonProvider.Sqlite => new SqliteConnection(connectionString),
            ComparisonProvider.PostgreSql => new NpgsqlConnection(connectionString),
            ComparisonProvider.SqlServer => new SqlConnection(connectionString),
            _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, null)
        };
        try
        {
            connection.Open();
            SqliteFileDurability.Apply(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        keepAliveConnection?.Dispose();
        if (FilePath is null)
        {
            return;
        }

        SqliteFileDurability.Unregister(FilePath);
        using var poolKey = new SqliteConnection(ConnectionString);
        SqliteConnection.ClearPool(poolKey);
        TryDelete(FilePath);
        TryDelete(FilePath + "-wal");
        TryDelete(FilePath + "-shm");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Ignore transient temp-file cleanup locks on shutdown.
        }
        catch (UnauthorizedAccessException)
        {
            // Ignore transient temp-file cleanup locks on shutdown.
        }
    }
}
