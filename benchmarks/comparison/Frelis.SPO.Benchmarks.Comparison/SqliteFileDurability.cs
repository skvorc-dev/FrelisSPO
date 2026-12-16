using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Frelis.SPO.Benchmarks.Comparison;

/// <summary>Applies the selected durability once to each physical SQLite handle for a file fixture.</summary>
internal sealed class SqliteFileDurability(SqliteStorageMode storageMode)
{
    private static readonly ConcurrentDictionary<string, SqliteFileDurability> Files = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<sqlite3, object> initializedHandles = new();

    internal static void Register(string path, SqliteStorageMode mode)
    {
        if (!Files.TryAdd(path, new SqliteFileDurability(mode)))
            throw new InvalidOperationException("The SQLite file is already a comparison target.");
    }

    internal static void Unregister(string path) => Files.TryRemove(path, out _);

    internal static string? Label(ComparisonProvider provider, SqliteStorageMode mode) =>
        provider == ComparisonProvider.Sqlite ? mode switch
        {
            SqliteStorageMode.TempFile => "FULL",
            SqliteStorageMode.TempFileNormal => "NORMAL",
            _ => null
        } : null;

    internal static bool IsFile(string connectionString) =>
        Files.ContainsKey(ConfiguredDataSource(connectionString));

    // An open connection may report SQLite's symlink-resolved path. The registration uses the configured spelling.
    private static string ConfiguredDataSource(string connectionString) =>
        new SqliteConnectionStringBuilder(connectionString).DataSource;

    internal static DbConnection CreateConnection(string connectionString)
    {
        var connection = new SqliteConnection(connectionString);
        Observe(connection);
        return connection;
    }

    internal static void Observe(DbConnection connection) => connection.StateChange += OnStateChange;

    private static void OnStateChange(object? sender, StateChangeEventArgs args)
    {
        if (args.CurrentState == ConnectionState.Open && sender is SqliteConnection connection)
            Apply(connection);
    }

    internal static void Apply(DbConnection connection)
    {
        if (connection is not SqliteConnection sqlite || !Files.TryGetValue(ConfiguredDataSource(sqlite.ConnectionString), out var settings))
            return;

        var handle = sqlite.Handle ?? throw new InvalidOperationException("The SQLite target connection must be open.");
        if (settings.initializedHandles.TryGetValue(handle, out _))
            return;

        using var command = sqlite.CreateCommand();
        command.CommandText = settings.Mode == SqliteStorageMode.TempFileNormal
            ? "PRAGMA synchronous = NORMAL"
            : "PRAGMA synchronous = FULL";
        command.ExecuteNonQuery();
        settings.initializedHandles.Add(handle, new object());
    }

    private SqliteStorageMode Mode { get; } = storageMode;
}
