// SPDX-License-Identifier: MIT
// Copyright (c) 2026 FrankenSPO contributors. See LICENSE in the repository root.
// Contributed by the copyright holder under MIT, 2026-11-16, from a consumer project of the same owner.

using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Text;

namespace Frelis.SPO.Provider.SQLite.Text;

/// <summary>
/// Keeps the indexes that use a FrankenSPO collation in the order of this process's collation data (D-154): the version each collation was
/// built with is recorded in the database, and a change rebuilds the indexes that use it.
/// </summary>
/// <remarks>
/// The collations come from the machine's ICU library. An index is only correct for the order it was built with, so after an operating system
/// or runtime upgrade that changes the data, an index could return rows in the wrong order or miss them. The record is a table of its own,
/// <c>spo_collations</c> (one row per collation: SQL name and version), never <c>PRAGMA user_version</c>, which belongs to the application.
/// </remarks>
internal static class SqliteCollationVersions
{
    /// <summary>The table that records the version of each collation.</summary>
    internal const string TableName = "spo_collations";

    /// <summary>The FrankenSPO collations the model's columns use, by SQL name; empty for a model that declares none.</summary>
    internal static Dictionary<string, TextCollation> Used(SchemaModel model)
    {
        var used = new Dictionary<string, TextCollation>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in model.Tables.SelectMany(static t => t.Columns))
            // Activation resolved every declared collation (CollationCheck), so a null here cannot happen for an activated model.
            if (column is { StorageType: SpoStorageType.String, Collation: { } name }
                && TextCollation.TryResolve(name, column.CollationIgnoresCase, invariantGlobalization: false) is { } collation)
                used.TryAdd(collation.SqlName, collation);
        return used;
    }

    /// <summary>The collation SQLite keeps for one column (<c>BINARY</c> without a declared one), or null when the column is not found.</summary>
    internal static string? ColumnCollation(SqliteConnection connection, string table, string column)
    {
        var result = SQLitePCL.raw.sqlite3_table_column_metadata(connection.Handle, "main", table, column,
            out _, out var collation, out _, out _, out _);
        return result == SQLitePCL.raw.SQLITE_OK ? collation : null;
    }

    /// <summary>Records the current version of every used collation; for a database whose tables were just created.</summary>
    internal static void Record(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyDictionary<string, TextCollation> used)
    {
        if (used.Count == 0)
            return;
        EnsureTable(connection, transaction);
        foreach (var collation in used.Values)
            Write(connection, transaction, collation);
    }

    /// <summary>
    /// Compares the recorded versions with this process's. <see cref="SpoSchemaMode.CheckOnly"/> adds a difference for each index of a changed
    /// collation; any other mode rebuilds those indexes and records the new versions, in <paramref name="transaction"/>.
    /// </summary>
    internal static void Check(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyDictionary<string, TextCollation> used,
        SpoSchemaMode mode, List<SpoSchemaDifference> differences)
    {
        if (used.Count == 0)
            return;
        var recorded = ReadRecorded(connection, transaction);
        var changed = used.Values.Where(c => !recorded.TryGetValue(c.SqlName, out var version) || version != c.Version).ToList();
        if (changed.Count == 0)
            return;
        var names = new HashSet<string>(changed.Select(static c => c.SqlName), StringComparer.OrdinalIgnoreCase);
        var indexes = IndexesUsing(connection, transaction, names);
        if (mode == SpoSchemaMode.CheckOnly)
        {
            differences.AddRange(indexes.Select(static i => new SpoSchemaDifference(SpoSchemaMismatchKind.CollationVersionChanged, i.Table, i.Index)));
            return;
        }
        // The index names come from the database's own catalog and are quoted as identifiers; REINDEX takes no parameters.
        foreach (var (_, index) in indexes)
            Execute(connection, transaction, "REINDEX " + QuoteName(index));
        EnsureTable(connection, transaction);
        foreach (var collation in changed)
            Write(connection, transaction, collation);
    }

    // Every index of the database with a key column in one of the collations, the ones SQLite makes for UNIQUE and PRIMARY KEY included.
    private static List<(string Table, string Index)> IndexesUsing(SqliteConnection connection, SqliteTransaction transaction, HashSet<string> collations)
    {
        var found = new List<(string Table, string Index)>();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT DISTINCT m.tbl_name, m.name, x.coll FROM sqlite_master m, pragma_index_xinfo(m.name) x "
            + "WHERE m.type = 'index' AND x.key = 1 ORDER BY m.tbl_name, m.name";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            if (!reader.IsDBNull(2) && collations.Contains(reader.GetString(2)) && (found.Count == 0 || found[^1].Index != reader.GetString(1)))
                found.Add((reader.GetString(0), reader.GetString(1)));
        return found;
    }

    private static Dictionary<string, string> ReadRecorded(SqliteConnection connection, SqliteTransaction transaction)
    {
        var recorded = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name = $name";
        command.Parameters.AddWithValue("$name", TableName);
        if (command.ExecuteScalar() is null)
            return recorded;
        command.Parameters.Clear();
        command.CommandText = $"SELECT name, version FROM {QuoteName(TableName)}";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            recorded[reader.GetString(0)] = reader.GetString(1);
        return recorded;
    }

    internal static IReadOnlyList<string> RenderRecords(SqliteConnection connection, SqliteTransaction transaction,
        IReadOnlyDictionary<string, TextCollation> used, bool installing)
    {
        if (used.Count == 0)
            return [];
        var recorded = installing ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : ReadRecorded(connection, transaction);
        var changed = used.Values.Where(collation => !recorded.TryGetValue(collation.SqlName, out var version) || version != collation.Version).ToArray();
        if (changed.Length == 0)
            return [];

        var sql = new List<string>();
        if (!installing)
            foreach (var collation in changed)
                sql.Add("REINDEX " + QuoteName(collation.SqlName));
        sql.Add(CreateVersionTableSql);
        var dialect = Sql.SqliteDialect.Instance;
        foreach (var collation in changed)
        {
            var name = dialect.Literal(new SchemaColumn("name", SpoStorageType.String, false), collation.SqlName);
            var version = dialect.Literal(new SchemaColumn("version", SpoStorageType.String, false), collation.Version);
            sql.Add(UpsertVersionSql(name, version));
        }
        return sql;
    }

    private static string CreateVersionTableSql =>
        $"CREATE TABLE IF NOT EXISTS {QuoteName(TableName)} (\"name\" TEXT NOT NULL PRIMARY KEY, \"version\" TEXT NOT NULL)";

    private static string UpsertVersionSql(string name, string version) =>
        $"INSERT INTO {QuoteName(TableName)} (\"name\", \"version\") VALUES ({name}, {version}) "
        + "ON CONFLICT (\"name\") DO UPDATE SET \"version\" = excluded.\"version\"";

    private static void EnsureTable(SqliteConnection connection, SqliteTransaction transaction) =>
        Execute(connection, transaction, CreateVersionTableSql);

    private static void Write(SqliteConnection connection, SqliteTransaction transaction, TextCollation collation)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = UpsertVersionSql("$name", "$version");
        command.Parameters.AddWithValue("$name", collation.SqlName);
        command.Parameters.AddWithValue("$version", collation.Version);
        command.ExecuteNonQuery();
    }

    // A name read from the catalog may be anything SQLite accepts, so it is quoted with its quotes doubled rather than validated as a model identifier.
    private static string QuoteName(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql) =>
        Frelis.SPO.Provider.SQLite.Schema.SqliteSchemaInitializer.Execute(connection, transaction, sql);

}
