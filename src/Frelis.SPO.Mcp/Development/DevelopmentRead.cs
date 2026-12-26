using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Mcp.Model;
using Frelis.SPO.Provider.SQLite;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Frelis.SPO.Mcp.Development;

internal sealed class DevelopmentRead(ModelInputs inputs, ModelCatalog models)
{
    internal const int MaximumSqlLength = 16_384;
    private const int MaximumColumns = 32;
    private const int MaximumRows = 100;
    private const int MaximumCellLength = 2_048;
    private static readonly TimeSpan QueryBudget = TimeSpan.FromSeconds(3);

    private static readonly HashSet<string> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        "abs", "avg", "coalesce", "count", "glob", "ifnull", "instr", "length", "like", "lower", "ltrim",
        "max", "min", "nullif", "replace", "round", "rtrim", "substr", "sum", "total", "trim", "typeof", "upper",
    };

    internal object Query(string sql, JsonElement parameters)
    {
        if (inputs.DevelopmentDatabase is not { } path)
            throw new ModelToolException("Set --development-sqlite to the local development database when launching the tool.");

        try
        {
            if (sql.Contains('\0'))
                throw new ModelToolException("Supply exactly one SELECT statement.");
            RawSqlGuard.CheckSelect(sql);
        }
        catch (SpoObjectSpaceException error)
        {
            throw new ModelToolException("Supply exactly one SELECT statement.", error.Code);
        }

        var definition = models.Configured.Definition;
        var options = definition.Options;
        if (options.TenantMode || options.CompanyMode || options.ContextAdmission is not null || options.QueryFilters.Count != 0 || options.FieldAccess.Count != 0
            || definition.Entities.Any(static entity => entity.GlobalFilters.Count != 0))
            throw new ModelToolException("Use an unrestricted development model for direct SQLite inspection.");

        try
        {
            var allowed = ReadableColumns(definition.Bind(new SqliteProvider()));
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = Path.GetFullPath(path),
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = (int)QueryBudget.TotalSeconds,
            }.ToString();
            using var connection = new SqliteConnection(connectionString);
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            BindParameters(command, parameters);
            connection.Open();
            if (connection.Handle is not { } handle || raw.sqlite3_db_readonly(handle, "main") != 1)
                throw new ModelToolException("The development database must open read-only.");

            // Hold the schema and the SELECT in one snapshot so a concurrent schema change cannot replace an authorized column.
            using var transaction = connection.BeginTransaction(deferred: true);
            command.Transaction = transaction;
            CheckPhysicalSchema(connection, transaction, allowed);
            if (raw.sqlite3_set_authorizer(handle, Authorize, allowed) != raw.SQLITE_OK)
                throw new ModelToolException("The development database cannot be used with read-only authorization.");

            try
            {
                var timer = Stopwatch.StartNew();
                raw.sqlite3_progress_handler(handle, 1000, static state => ((Stopwatch)state).Elapsed > QueryBudget ? 1 : 0, timer);
                raw.sqlite3_limit(handle, raw.SQLITE_LIMIT_LENGTH, 1_048_576);
                return ReadResult(command);
            }
            finally
            {
                raw.sqlite3_progress_handler(handle, 0, null, null);
                raw.sqlite3_set_authorizer(handle, (strdelegate_authorizer?)null, null);
            }
        }
        catch (SpoModelException error)
        {
            throw new ModelToolException("The configured model cannot be bound for development reads.", error.Code);
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            throw new ModelToolException("SQLite refused the development read. Check the statement, parameters, and allowed model columns.");
        }
    }

    private static object ReadResult(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        if (reader.FieldCount > MaximumColumns)
            throw new ModelToolException($"Select at most {MaximumColumns} result columns.");

        var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
        var rows = new List<object?[]>();
        while (reader.Read())
        {
            if (rows.Count == MaximumRows)
                return new { columns, rows, limited = true };

            var row = new object?[reader.FieldCount];
            for (int i = 0; i < row.Length; i++)
                row[i] = DisplayValue(reader.GetValue(i));
            rows.Add(row);
        }
        return new { columns, rows, limited = false };
    }

    private static void CheckPhysicalSchema(SqliteConnection connection, SqliteTransaction transaction,
        Dictionary<string, HashSet<string>> allowed)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT name FROM pragma_table_list WHERE schema = 'main' AND type = 'table'";
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                tables.Add(reader.GetString(0));

        command.CommandText = "SELECT name FROM pragma_table_xinfo(@table, 'main') WHERE hidden = 0";
        var name = command.Parameters.Add("@table", SqliteType.Text);
        foreach (var table in allowed.Keys.ToArray())
        {
            if (!tables.Contains(table) || table.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase))
            {
                allowed.Remove(table);
                continue;
            }

            name.Value = table;
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var reader = command.ExecuteReader())
                while (reader.Read())
                    columns.Add(reader.GetString(0));
            allowed[table].IntersectWith(columns);
            if (allowed[table].Count == 0)
                allowed.Remove(table);
        }
    }

    private static Dictionary<string, HashSet<string>> ReadableColumns(SpoModel model)
    {
        var tables = model.Schema.Tables.Select(static table => table.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var allowed = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var denied = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var metadata in model.Entities)
        {
            if (model.FindEntity(metadata.ClrName) is not { } entity)
                continue;
            if (entity.Levels is { } levels)
            {
                foreach (var level in levels)
                    for (int index = 0; index < level.Columns.Length; index++)
                        Record(level.Table, index, level.Columns[index]);
            }
            else
                for (int index = 0; index < entity.Table.Columns.Count; index++)
                    Record(entity.Table, index, index);

            void Record(SchemaTable table, int column, int mappedColumn)
            {
                if (mappedColumn < 0 || !tables.Contains(table.Name) || entity.PropertyAt(mappedColumn) is not { } property)
                    return;
                var target = metadata.SecurityRelevant || FilesModule.IsInternal(metadata.Id) || property.ExportExclude || entity.IsProtectedColumn(mappedColumn)
                    ? denied : allowed;
                if (!target.TryGetValue(table.Name, out var columns))
                    target.Add(table.Name, columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                columns.Add(table.Columns[column].Name);
            }
        }

        foreach (var (name, columns) in denied)
            if (allowed.TryGetValue(name, out var readable))
            {
                readable.ExceptWith(columns);
                if (readable.Count == 0)
                    allowed.Remove(name);
            }
        return allowed;
    }

    private static int Authorize(object state, int action, string? first, string? second, string? database, string? origin) =>
        action switch
        {
            raw.SQLITE_SELECT => raw.SQLITE_OK,
            raw.SQLITE_FUNCTION when second is not null && Functions.Contains(second) => raw.SQLITE_OK,
            raw.SQLITE_READ when first is not null && second is not null && string.IsNullOrEmpty(origin)
                && ((Dictionary<string, HashSet<string>>)state).TryGetValue(first, out var columns)
                && (second.Length == 0 ? database is null or "main" : database == "main" && columns.Contains(second)) => raw.SQLITE_OK,
            _ => raw.SQLITE_DENY,
        };

    private static void BindParameters(SqliteCommand command, JsonElement parameters)
    {
        if (parameters.ValueKind == JsonValueKind.Undefined)
            return;

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in parameters.EnumerateObject())
        {
            var name = parameter.Name;
            if (name.Length is < 2 or > 65 || name[0] != '@' || !(char.IsAsciiLetter(name[1]) || name[1] == '_')
                || !name.Skip(1).All(static character => char.IsAsciiLetterOrDigit(character) || character == '_')
                || !names.Add(name))
                throw new ModelToolException("Use unique @name parameters with letters, digits and underscores.");

            object value = parameter.Value.ValueKind switch
            {
                JsonValueKind.Null => DBNull.Value,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => parameter.Value.GetString()!,
                JsonValueKind.Number when parameter.Value.TryGetInt64(out var number) => number,
                JsonValueKind.Number when parameter.Value.TryGetDouble(out var number) && double.IsFinite(number) => number,
                _ => throw new ModelToolException("Bind only scalar JSON parameter values."),
            };
            command.Parameters.AddWithValue(name, value);
        }
    }

    private static object? DisplayValue(object value) => value switch
    {
        DBNull => null,
        string text when text.Length > MaximumCellLength => text[..MaximumCellLength] + "…",
        byte[] bytes when bytes.Length > MaximumCellLength => $"BLOB ({bytes.Length} bytes)",
        double number when !double.IsFinite(number) => number.ToString(CultureInfo.InvariantCulture),
        _ => value,
    };
}
