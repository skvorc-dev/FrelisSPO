using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Sql;
using Microsoft.Data.Sqlite;

namespace Frelis.SPO.Provider.SQLite.Migrations;

/// <summary>Reuses the catalog-based SQLite rebuild to add or change a declared default.</summary>
internal static class SqliteDefaultMigration
{
    internal static void Run(SqliteConnection connection, SqliteTransaction transaction, SpoMigrationOperation operation, string table, Action<string>? write = null)
    {
        var column = operation.Column!;
        var kind = operation.Kind.ToString();
        var expression = ColumnDefaultSql.ForMigration(column, "SQLite", table);
        var adding = operation.Kind == SpoMigrationOperationKind.AddColumn;
        if (operation.ForeignKeys.Count != 0
            || SqliteTenantSwitch.Scalar(connection, transaction,
                "SELECT 1 FROM sqlite_master WHERE type = 'trigger' AND tbl_name = $t LIMIT 1", table) is not null)
            throw SqliteTenantSwitch.NotConvertible(kind, table, column.Name);

        var catalog = SqliteTenantSwitch.Read(connection, transaction, table, kind, allowGeneratedKey: true);
        var index = catalog.Columns.FindIndex(c => SqliteTenantSwitch.Same(c.Name, column.Name));
        if (adding == (index >= 0))
            throw SqliteTenantSwitch.NotConvertible(kind, table, column.Name);

        // A catalog may report an expression without its surrounding parentheses. Validate before re-emitting a default.
        var definitions = catalog.Columns.Select(c => Definition(c, table, kind)).ToList();
        var into = catalog.Columns.ConvertAll(static c => SqliteTenantSwitch.Q(c.Name));
        var select = into.ToList();
        if (adding)
        {
            var schema = SqliteMigrationRenderer.ToSchema(column, table);
            definitions.Add(Definition(new(column.Name, SqliteDialect.Instance.ColumnType(schema), !column.IsNullable, expression)
            {
                Collation = SqliteDialect.CollationOf(schema),
            }, table, kind));
            into.Add(SqliteTenantSwitch.Q(column.Name));
            select.Add(ColumnDefaultSql.Parenthesized(expression!));
        }
        else
            definitions[index] = Definition(catalog.Columns[index] with { Default = expression }, table, kind);

        var foreignKeys = new List<(string[], string, string[])>();
        foreach (var key in catalog.ForeignKeys)
        {
            var target = key.Referenced.Any(string.IsNullOrEmpty)
                ? SqliteTenantSwitch.Read(connection, transaction, key.Table, kind, allowGeneratedKey: true).PrimaryKey.ToArray() : key.Referenced.ToArray();
            foreignKeys.Add((key.Columns.ToArray(), key.Table, target));
        }
        var targetTable = new SqliteTenantSwitch.Target(table, definitions, catalog.PrimaryKey, foreignKeys,
            catalog.Uniques.ConvertAll(static columns => columns.ToArray()),
            catalog.Indexes.ConvertAll(ix => SqliteTenantSwitch.CreateIndex(ix.Name, table, ix.Columns, ix.Unique, ix.Condition)), into, select)
        { GeneratedKey = catalog.GeneratedKey, Sequence = catalog.Sequence };
        SqliteTenantSwitch.Rebuild(connection, transaction, [table], [targetTable], "spo_tmp_default_", kind, write);
    }

    private static string Definition(SqliteTenantSwitch.CatalogColumn column, string table, string kind)
    {
        if (column.Default is not { } expression)
            return SqliteTenantSwitch.Definition(column);
        if (!ColumnDefaultSql.IsExpression(expression))
            throw SqliteTenantSwitch.NotConvertible(kind, table, column.Name);
        return SqliteTenantSwitch.Definition(column with { Default = ColumnDefaultSql.Parenthesized(expression) });
    }
}
