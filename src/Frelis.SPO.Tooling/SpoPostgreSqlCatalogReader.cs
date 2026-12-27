using System.Data;
using System.Data.Common;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Npgsql;

namespace Frelis.SPO.Tooling;

/// <summary>Reads tables and views from PostgreSQL user schemas.</summary>
public sealed class SpoPostgreSqlCatalogReader : ISpoCatalogReader
{
    /// <inheritdoc />
    public async Task<SpoCatalogModel> ReadAsync(DbConnection connection, SpoCatalogReadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var postgres = CatalogRead.OpenConnection<NpgsqlConnection>(connection);
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new SpoCatalogReadOptions();
        await using var transaction = await postgres.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        await using (var readOnly = postgres.CreateCommand())
        {
            readOnly.Transaction = transaction;
            readOnly.CommandText = "SET TRANSACTION READ ONLY";
            await readOnly.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        const string list = """
            SELECT c.oid::bigint, n.nspname::text, c.relname::text, c.relkind::text
            FROM pg_catalog.pg_class AS c
            JOIN pg_catalog.pg_namespace AS n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r', 'p', 'v', 'm')
              AND left(n.nspname::text, 3) <> 'pg_' AND n.nspname <> 'information_schema'
              AND (@schema IS NULL OR n.nspname::text = @schema)
              AND (c.relkind IN ('v', 'm') OR (
                (cardinality(@include) = 0 OR c.relname::text = ANY(@include)) AND
                NOT EXISTS (SELECT 1 FROM unnest(@exclude) AS excluded(name) WHERE excluded.name = c.relname::text)))
            ORDER BY n.nspname, c.relname
            """;
        var objects = await CatalogRead.QueryAsync(postgres, transaction, list, command =>
        {
            CatalogRead.Parameter(command, "schema", options.Schema, DbType.String);
            CatalogRead.Parameter(command, "include", options.IncludeTables.ToArray());
            CatalogRead.Parameter(command, "exclude", options.ExcludeTables.ToArray());
        }, static row => new CatalogObject(row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetString(3) is "v" or "m"),
            cancellationToken).ConfigureAwait(false);
        if (objects.Count == 0)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SpoCatalogModel([], []);
        }

        var ids = objects.Select(static item => item.Id).ToArray();
        var tableIds = objects.Where(static item => !item.IsView).Select(static item => item.Id).ToArray();
        var columns = await ReadColumnsAsync(postgres, transaction, ids, cancellationToken).ConfigureAwait(false);
        var indexes = await ReadIndexesAsync(postgres, transaction, tableIds, cancellationToken).ConfigureAwait(false);
        var keys = await ReadForeignKeysAsync(postgres, transaction, tableIds, cancellationToken).ConfigureAwait(false);

        var tables = new List<SpoCatalogTable>();
        var views = new List<SpoCatalogView>();
        foreach (var item in objects)
        {
            var definitions = columns[item.Id].Select(static column => column.Definition).ToArray();
            if (item.IsView)
                views.Add(new SpoCatalogView(item.Schema, item.Name, definitions));
            else
            {
                var primary = columns[item.Id].Where(static column => column.KeyOrder > 0).OrderBy(static column => column.KeyOrder)
                    .Select(static column => column.Definition.Name).ToArray();
                tables.Add(new SpoCatalogTable(item.Schema, item.Name, CatalogRead.WithoutPrefix(item.Name, options.TablePrefix),
                    definitions, primary, keys[item.Id].ToArray(), indexes[item.Id].ToArray()));
            }
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new SpoCatalogModel(tables, views);
    }

    private static async Task<ILookup<long, Column>> ReadColumnsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, long[] ids,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT a.attrelid::bigint, a.attname::text, pg_catalog.format_type(t.oid, a.atttypmod), t.typname::text,
                   tn.nspname = 'pg_catalog', a.attnotnull, a.attidentity::text, a.attgenerated::text,
                   pg_catalog.pg_get_expr(d.adbin, d.adrelid),
            """ + " " + PostgreSqlDialect.CatalogPrimaryKeyPosition + """
            FROM pg_catalog.pg_attribute AS a
            JOIN pg_catalog.pg_class AS c ON c.oid = a.attrelid
            JOIN pg_catalog.pg_type AS t ON t.oid = a.atttypid
            JOIN pg_catalog.pg_namespace AS tn ON tn.oid = t.typnamespace
            LEFT JOIN pg_catalog.pg_attrdef AS d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
            WHERE a.attrelid::bigint = ANY(@oids) AND a.attnum > 0 AND NOT a.attisdropped
            ORDER BY a.attrelid, a.attnum
            """;
        var columns = await CatalogRead.QueryAsync(connection, transaction, sql, command => CatalogRead.Parameter(command, "oids", ids),
            ReadColumn, cancellationToken).ConfigureAwait(false);
        return columns.ToLookup(static column => column.TableId);
    }

    private static Column ReadColumn(DbDataReader row)
    {
        var native = row.GetString(2);
        var type = CatalogType.PostgreSql(row.GetString(3), native, row.GetBoolean(4));
        var identity = row.GetString(6).Length > 0;
        var computed = row.GetString(7).Length > 0;
        var defaultSql = CatalogRead.NullableText(row, 8);
        var keyOrder = row.GetInt64(9);
        var generation = identity ? SpoCatalogKeyGeneration.Identity
            : defaultSql?.StartsWith("nextval(", StringComparison.Ordinal) == true ? SpoCatalogKeyGeneration.Sequence : SpoCatalogKeyGeneration.None;
        return new Column(row.GetInt64(0), keyOrder, new SpoCatalogColumn(row.GetString(1), native, type.StorageType,
            !row.GetBoolean(5), type.MaxLength, type.Precision, type.Scale, computed ? null : defaultSql, generation, computed));
    }

    private static async Task<ILookup<long, SpoCatalogIndex>> ReadIndexesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        long[] ids, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT x.indrelid::bigint, x.indexrelid::bigint, i.relname::text, x.indisunique,
                   pg_catalog.pg_get_expr(x.indpred, x.indrelid), a.attname::text, k.position > x.indnkeyatts,
                   pg_catalog.pg_index_column_has_property(x.indexrelid, k.position::integer, 'desc') IS TRUE
            FROM pg_catalog.pg_index AS x
            JOIN pg_catalog.pg_class AS i ON i.oid = x.indexrelid
            CROSS JOIN LATERAL unnest(x.indkey::smallint[]) WITH ORDINALITY AS k(attnum, position)
            LEFT JOIN pg_catalog.pg_attribute AS a ON a.attrelid = x.indrelid AND a.attnum = k.attnum
            WHERE x.indrelid::bigint = ANY(@oids) AND NOT x.indisprimary AND x.indisvalid
            ORDER BY x.indrelid, i.relname, x.indexrelid, k.position
            """;
        var entries = await CatalogRead.QueryAsync(connection, transaction, sql, command => CatalogRead.Parameter(command, "oids", ids),
            static row => new IndexEntry(row.GetInt64(0), row.GetInt64(1), row.GetString(2), row.GetBoolean(3), CatalogRead.NullableText(row, 4),
                new SpoCatalogIndexColumn(CatalogRead.NullableText(row, 5), row.GetBoolean(7), row.GetBoolean(6))),
            cancellationToken).ConfigureAwait(false);
        return entries.GroupBy(static entry => (entry.TableId, entry.IndexId)).ToLookup(static group => group.Key.TableId, static group =>
        {
            var first = group.First();
            return new SpoCatalogIndex(first.Name, first.Unique, group.Select(static entry => entry.Column).ToArray(), first.Predicate);
        });
    }

    private static async Task<ILookup<long, SpoCatalogForeignKey>> ReadForeignKeysAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        long[] ids, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT f.conrelid::bigint, f.oid::bigint, f.conname::text, a.attname::text, rn.nspname::text, r.relname::text, b.attname::text,
                   f.confupdtype::text, f.confdeltype::text
            FROM pg_catalog.pg_constraint AS f
            JOIN pg_catalog.pg_class AS r ON r.oid = f.confrelid
            JOIN pg_catalog.pg_namespace AS rn ON rn.oid = r.relnamespace
            CROSS JOIN LATERAL unnest(f.conkey, f.confkey) WITH ORDINALITY AS k(source, target, position)
            JOIN pg_catalog.pg_attribute AS a ON a.attrelid = f.conrelid AND a.attnum = k.source
            JOIN pg_catalog.pg_attribute AS b ON b.attrelid = f.confrelid AND b.attnum = k.target
            WHERE f.contype = 'f' AND f.conrelid::bigint = ANY(@oids)
            ORDER BY f.conrelid, f.conname, f.oid, k.position
            """;
        var pairs = await CatalogRead.QueryAsync(connection, transaction, sql, command => CatalogRead.Parameter(command, "oids", ids),
            static row => new ForeignPair(row.GetInt64(0), row.GetInt64(1), row.GetString(2), row.GetString(3), row.GetString(4),
                row.GetString(5), row.GetString(6), Action(row.GetString(7)), Action(row.GetString(8))),
            cancellationToken).ConfigureAwait(false);
        return pairs.GroupBy(static pair => (pair.TableId, pair.ForeignId)).ToLookup(static group => group.Key.TableId, static group =>
        {
            var first = group.First();
            return new SpoCatalogForeignKey(first.Name, group.Select(static pair => pair.Column).ToArray(), first.TargetSchema, first.TargetTable,
                group.Select(static pair => pair.TargetColumn).ToArray(), first.OnUpdate, first.OnDelete);
        });
    }

    private static string Action(string code) => code switch
    {
        "a" => "NO ACTION",
        "r" => "RESTRICT",
        "c" => "CASCADE",
        "n" => "SET NULL",
        "d" => "SET DEFAULT",
        _ => code,
    };

    private sealed record CatalogObject(long Id, string Schema, string Name, bool IsView);
    private sealed record Column(long TableId, long KeyOrder, SpoCatalogColumn Definition);
    private sealed record IndexEntry(long TableId, long IndexId, string Name, bool Unique, string? Predicate, SpoCatalogIndexColumn Column);
    private sealed record ForeignPair(long TableId, long ForeignId, string Name, string Column, string TargetSchema, string TargetTable,
        string TargetColumn, string OnUpdate, string OnDelete);
}
