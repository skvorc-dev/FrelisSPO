using Frelis.SPO.Abstractions.Migrations;
using Microsoft.Data.Sqlite;
using static Frelis.SPO.Provider.SQLite.Migrations.SqliteTenantSwitch;

namespace Frelis.SPO.Provider.SQLite.Migrations;

internal static class SqliteGeneratedKeyMigration
{
    internal static void Run(SqliteConnection connection, SqliteTransaction transaction, SpoMigrationOperation operation, string table, Action<string>? write = null)
    {
        var column = operation.Column!;
        var kind = operation.Kind.ToString();
        var catalog = Read(connection, transaction, table, kind, allowGeneratedKey: true);
        if (catalog.PrimaryKey.Count != 1 || !Same(catalog.PrimaryKey[0], column.Name)
            || !catalog.Columns.Any(c => Same(c.Name, column.Name) && Same(c.Type, "INTEGER") && c.Default is null && c.Collation is null))
            throw NotConvertible(kind, table, column.Name);
        if (column.IsGenerated == (catalog.GeneratedKey is not null))
            return;

        var foreignKeys = new List<(string[], string, string[])>();
        foreach (var reference in catalog.ForeignKeys)
        {
            var referenced = reference.Referenced.Any(string.IsNullOrEmpty)
                ? Read(connection, transaction, reference.Table, kind, allowGeneratedKey: true).PrimaryKey.ToArray()
                : reference.Referenced.ToArray();
            foreignKeys.Add((reference.Columns.ToArray(), reference.Table, referenced));
        }
        var copy = catalog.Columns.ConvertAll(static c => Q(c.Name));
        var target = new Target(table, catalog.Columns.ConvertAll(Definition), catalog.PrimaryKey, foreignKeys,
            catalog.Uniques.ConvertAll(static columns => columns.ToArray()),
            catalog.Indexes.ConvertAll(index => CreateIndex(index.Name, table, index.Columns, index.Unique, index.Condition)), copy, copy)
        {
            GeneratedKey = column.IsGenerated ? catalog.PrimaryKey[0] : null,
        };
        Rebuild(connection, transaction, [table], [target], "spo_tmp_generated_key_", kind, write);
    }
}
