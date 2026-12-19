using System.Globalization;
using System.Text;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Migrations;

/// <summary>Writes the literals and transaction boundaries needed by a standalone migration script.</summary>
internal sealed class MigrationScriptSql(
    ISqlDialect dialect,
    SqlValueConverter converter,
    IReadOnlyList<string> transactionStart,
    string commit,
    Func<string, string>? isolateBatch = null)
{
    public string Insert(SchemaTable table, IReadOnlyList<object?> values)
    {
        var columns = string.Join(", ", table.Columns.Select(column => dialect.QuoteIdentifier(column.Name)));
        var literals = string.Join(", ", table.Columns.Select((column, i) => Value(table, column, values[i])));
        return $"INSERT INTO {dialect.QuoteTable(table.Name)} ({columns}) VALUES ({literals})";
    }

    public string UpdateByKey(SchemaTable table, IReadOnlyList<SpoColumnValue> changes, object key)
    {
        var assignments = string.Join(", ", changes.Select(change => $"{dialect.QuoteIdentifier(change.Column)} = "
            + Value(table, table.Columns.First(column => column.Name == change.Column), change.Value)));
        var keyColumn = table.Columns.First(column => column.Name == table.PrimaryKey.Single());
        return $"UPDATE {dialect.QuoteTable(table.Name)} SET {assignments} "
            + $"WHERE {dialect.QuoteIdentifier(keyColumn.Name)} = {Value(table, keyColumn, key)}";
    }

    public string UpdateHistory(SchemaTable table, string columnName, string value, string stream, long version)
    {
        var column = table.Columns.First(column => column.Name == columnName);
        var streamColumn = table.Columns.First(static column => column.Name == "stream");
        return $"UPDATE {dialect.QuoteTable(table.Name)} SET {dialect.QuoteIdentifier(column.Name)} = {Value(table, column, value)} "
            + $"WHERE {dialect.QuoteIdentifier(streamColumn.Name)} = {Value(table, streamColumn, stream)} "
            + $"AND {dialect.QuoteIdentifier("version")} = {version.ToString(CultureInfo.InvariantCulture)}";
    }

    public string MarkInstallsAsApplied(SchemaHistory history)
    {
        var table = dialect.QuoteTable(history.TableName);
        var state = dialect.QuoteIdentifier("state");
        var kind = dialect.QuoteIdentifier("kind");
        return $"UPDATE {table} SET {state} = 'applied' WHERE {state} = 'unrecorded' AND {kind} = 'install'";
    }

    public string InsertHistory(SchemaHistory history, SchemaHistoryRecord record) =>
        Insert(history.Table,
        [
            record.Stream, record.Version, record.Name, record.Kind, record.AdoptedFrom, record.Checksum, record.ModelHash,
            record.Additive, record.State, record.AppliedAt, record.FrameworkVersion, record.DurationMs,
        ]);

    public string DataStatement(string sql) => isolateBatch is null ? sql : isolateBatch(sql);

    public void AddTransaction(List<string> destination, IEnumerable<string> statements)
    {
        destination.AddRange(transactionStart);
        destination.AddRange(statements);
        destination.Add(commit);
    }

    private string Value(SchemaTable table, SchemaColumn column, object? value) =>
        dialect.Literal(column, value is null ? null : converter(column, value, table.Name));

    public static string Render(IEnumerable<string> statements)
    {
        var text = new StringBuilder();
        foreach (var statement in statements)
        {
            var line = statement.TrimEnd();
            text.Append(line);
            if (!line.StartsWith("--", StringComparison.Ordinal) || line.Contains('\n'))
            {
                if (line.Contains("--", StringComparison.Ordinal))
                    text.Append("\n;");
                else if (!line.EndsWith(';'))
                    text.Append(';');
            }
            text.Append('\n');
        }
        return text.ToString();
    }

    public static string MigrationHeader(SchemaHistoryMigration migration)
    {
        var stream = CommentValue(migration.Stream);
        var name = CommentValue(migration.Name);
        var version = migration.Version.ToString(CultureInfo.InvariantCulture);
        return $"-- Migration {stream}:{version} {name} (checksum {migration.Checksum})";
    }

    private static string CommentValue(string value) =>
        string.Concat(value.Select(static character => char.IsControl(character) ? ' ' : character));
}
