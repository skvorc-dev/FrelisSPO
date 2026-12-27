using System.Data;
using System.Data.Common;
using System.Text.Json;
using Frelis.SPO.Provider.SQLite.Sql;
using Microsoft.Data.Sqlite;

namespace Frelis.SPO.Tooling;

/// <summary>Reads the main schema of a SQLite database.</summary>
public sealed class SpoSqliteCatalogReader : ISpoCatalogReader
{
    /// <inheritdoc />
    public async Task<SpoCatalogModel> ReadAsync(DbConnection connection, SpoCatalogReadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var sqlite = CatalogRead.OpenConnection<SqliteConnection>(connection);
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new SpoCatalogReadOptions();
        await using var transaction = sqlite.BeginTransaction(deferred: true);

        const string sql = """
            SELECT name, type, sql FROM main.sqlite_schema
            WHERE (@schema IS NULL OR @schema = 'main')
              AND substr(name, 1, 7) <> 'sqlite_'
              AND (type = 'view' OR (type = 'table'
                AND (json_array_length(@include) = 0 OR name IN (SELECT value FROM json_each(@include)))
                AND name NOT IN (SELECT value FROM json_each(@exclude) WHERE value IS NOT NULL)))
            ORDER BY name
            """;
        var objects = await CatalogRead.QueryAsync(sqlite, transaction, sql, command =>
        {
            CatalogRead.Parameter(command, "schema", options.Schema, DbType.String);
            CatalogRead.Parameter(command, "include", JsonSerializer.Serialize(options.IncludeTables.ToArray(), CatalogJsonContext.Default.StringArray));
            CatalogRead.Parameter(command, "exclude", JsonSerializer.Serialize(options.ExcludeTables.ToArray(), CatalogJsonContext.Default.StringArray));
        }, static row => new CatalogObject(row.GetString(0), row.GetString(1), CatalogRead.NullableText(row, 2)), cancellationToken).ConfigureAwait(false);

        var tables = new List<SpoCatalogTable>();
        var views = new List<SpoCatalogView>();
        var columnsByTable = new Dictionary<string, List<Column>>(StringComparer.Ordinal);
        foreach (var item in objects)
        {
            var columns = await ColumnsAsync(item.Name).ConfigureAwait(false);
            if (item.Kind == "view")
            {
                views.Add(new SpoCatalogView("main", item.Name, columns.Select(static column => column.ToCatalog()).ToArray()));
                continue;
            }

            var primary = PrimaryKey(columns).ToArray();
            var indexes = await ReadIndexesAsync(sqlite, transaction, item.Name, cancellationToken).ConfigureAwait(false);
            var rowId = primary.Length == 1 && !indexes.HasPrimaryKeyIndex
                && columns.Any(static column => column.KeyOrder == 1 && column.NativeType.Equals("INTEGER", StringComparison.OrdinalIgnoreCase));
            var generated = !rowId ? SpoCatalogKeyGeneration.None
                : SqliteDdl.FindKeyword(item.Definition, "AUTOINCREMENT", topLevel: false) >= 0
                    ? SpoCatalogKeyGeneration.AutoIncrement : SpoCatalogKeyGeneration.RowId;
            var foreignKeys = new List<SpoCatalogForeignKey>();
            var references = await CatalogRead.QueryAsync(sqlite, transaction, SqliteDialect.ForeignKeyColumns("@table, 'main'", catalog: true),
                command => CatalogRead.Parameter(command, "table", item.Name),
                static row => new Reference(row.GetInt64(0), row.GetString(1), row.GetString(2), CatalogRead.NullableText(row, 3),
                    row.GetString(4), row.GetString(5)), cancellationToken).ConfigureAwait(false);
            foreach (var group in references.GroupBy(static edge => edge.Id))
            {
                var reference = group.First();
                // The pragma reports the target as written in the REFERENCES clause; SQLite resolves it without regard to case, the
                // scaffolder compares it exactly, so it is given here in the spelling of the catalog.
                var targetTable = await CatalogNameAsync(reference.TargetTable).ConfigureAwait(false);
                var targets = group.Select(static edge => edge.TargetColumn).ToArray();
                if (targets.All(static name => name is null))
                {
                    var implicitKey = PrimaryKey(await ColumnsAsync(targetTable).ConfigureAwait(false)).ToArray();
                    if (implicitKey.Length == targets.Length)
                        targets = implicitKey;
                }
                var targetColumns = await ColumnsAsync(targetTable).ConfigureAwait(false);
                targets = targets.Select(target => target is null ? null
                    : targetColumns.FirstOrDefault(column => IdentifierEquals(column.Name, target))?.Name ?? target).ToArray();
                foreignKeys.Add(new SpoCatalogForeignKey(null, group.Select(static edge => edge.Column).ToArray(),
                    "main", targetTable, targets, reference.OnUpdate, reference.OnDelete));
            }

            tables.Add(new SpoCatalogTable("main", item.Name, CatalogRead.WithoutPrefix(item.Name, options.TablePrefix),
                columns.Select(column => column.ToCatalog(column.KeyOrder == 1 ? generated : SpoCatalogKeyGeneration.None)).ToArray(),
                primary, foreignKeys, indexes.Items));
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new SpoCatalogModel(tables, views);

        async Task<string> CatalogNameAsync(string name)
        {
            var found = await CatalogRead.QueryAsync(sqlite, transaction, "SELECT name FROM main.sqlite_schema WHERE type = 'table' AND name = @name COLLATE NOCASE ORDER BY name",
                command => CatalogRead.Parameter(command, "name", name), static row => row.GetString(0), cancellationToken).ConfigureAwait(false);
            return found.Contains(name, StringComparer.Ordinal) ? name : found.FirstOrDefault() ?? name;
        }

        async Task<List<Column>> ColumnsAsync(string name)
        {
            if (columnsByTable.TryGetValue(name, out var cached))
                return cached;

            var columns = await CatalogRead.QueryAsync(sqlite, transaction, SqliteDialect.DescribeCatalogColumns("@table, 'main'") + " ORDER BY cid",
                command => CatalogRead.Parameter(command, "table", name),
                static row => new Column(row.GetString(0), row.GetString(1), row.GetInt64(2) != 0, row.GetInt32(4),
                    row.GetInt32(5) != 0, CatalogRead.NullableText(row, 6)), cancellationToken).ConfigureAwait(false);
            columnsByTable.Add(name, columns);
            return columns;
        }
    }

    // SQLite folds only ASCII letters in identifiers; non-ASCII characters must match exactly.
    private static bool IdentifierEquals(string left, string right)
    {
        if (left.Length != right.Length)
            return false;
        for (var index = 0; index < left.Length; index++)
        {
            var a = left[index];
            var b = right[index];
            if (a == b)
                continue;
            if (!char.IsAsciiLetter(a) || !char.IsAsciiLetter(b) || char.ToUpperInvariant(a) != char.ToUpperInvariant(b))
                return false;
        }
        return true;
    }

    private static IEnumerable<string> PrimaryKey(IEnumerable<Column> columns) =>
        columns.Where(static column => column.KeyOrder > 0).OrderBy(static column => column.KeyOrder).Select(static column => column.Name);

    private static async Task<(IReadOnlyList<SpoCatalogIndex> Items, bool HasPrimaryKeyIndex)> ReadIndexesAsync(SqliteConnection connection,
        SqliteTransaction transaction, string table, CancellationToken cancellationToken)
    {
        const string list = """
            SELECT i.name, i."unique", i.origin, i.partial, s.sql
            FROM pragma_index_list(@table, 'main') AS i
            LEFT JOIN main.sqlite_schema AS s ON s.type = 'index' AND s.name = i.name
            ORDER BY i.name
            """;
        var indexes = await CatalogRead.QueryAsync(connection, transaction, list, command => CatalogRead.Parameter(command, "table", table),
            static row => new Index(row.GetString(0), row.GetInt64(1) != 0, row.GetString(2), row.GetInt64(3) != 0,
                CatalogRead.NullableText(row, 4)), cancellationToken).ConfigureAwait(false);
        var result = new List<SpoCatalogIndex>();
        foreach (var index in indexes)
        {
            if (index.Origin == "pk")
                continue;

            const string entries = """
                SELECT name, "desc" FROM pragma_index_xinfo(@index, 'main') WHERE "key" = 1 ORDER BY seqno
                """;
            var columns = await CatalogRead.QueryAsync(connection, transaction, entries,
                command => CatalogRead.Parameter(command, "index", index.Name),
                static row => new SpoCatalogIndexColumn(CatalogRead.NullableText(row, 0), row.GetInt64(1) != 0, isIncluded: false),
                cancellationToken).ConfigureAwait(false);
            var predicate = index.Partial ? SqliteDdl.IndexPredicate(index.Definition) : null;
            result.Add(new SpoCatalogIndex(index.Name, index.Unique, columns, predicate));
        }
        return (result, indexes.Any(static index => index.Origin == "pk"));
    }

    private sealed record CatalogObject(string Name, string Kind, string? Definition);
    private sealed record Reference(long Id, string TargetTable, string Column, string? TargetColumn, string OnUpdate, string OnDelete);
    private sealed record Index(string Name, bool Unique, string Origin, bool Partial, string? Definition);

    private sealed record Column(string Name, string NativeType, bool NotNull, int KeyOrder, bool IsComputed, string? DefaultSql)
    {
        internal SpoCatalogColumn ToCatalog(SpoCatalogKeyGeneration generation = SpoCatalogKeyGeneration.None)
        {
            var type = CatalogType.Sqlite(NativeType);
            // SQLite reports notnull=0 for an INTEGER PRIMARY KEY unless NOT NULL was written explicitly.
            return new SpoCatalogColumn(Name, NativeType, type.StorageType, !NotNull && generation == SpoCatalogKeyGeneration.None,
                type.MaxLength, type.Precision, type.Scale, IsComputed ? null : DefaultSql, generation, IsComputed);
        }
    }
}
