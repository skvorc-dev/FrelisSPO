using System.Globalization;
using System.Text.Json;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Provider.SqlServer.Sql;
using Microsoft.Data.SqlClient;

namespace Frelis.SPO.Provider.SqlServer.Schema;

/// <summary>
/// SQL Server append-only guard triggers on audit tables (D-92, card P1.F12.13): an <c>AFTER UPDATE, DELETE</c> trigger refuses the
/// statement unless the session value <c>spo.audit_purge</c> equals the current transaction's id, and on <c>spo_audit</c> allows the
/// sealer's one-time assignment of <c>seq</c> when it was null and every other column is unchanged.
/// </summary>
/// <remarks>
/// <para>A refusal rolls the whole transaction back: an error thrown in a trigger dooms it.</para>
/// <para>The trigger protects against bugs and casual SQL, not against someone who owns the tables, who can disable it; the split of
/// database roles is the protection. <c>TRUNCATE TABLE</c> fires no trigger.</para>
/// <para>The columns compared follow the current audit schema. Migration recreates a guard whose definition no longer matches.</para>
/// </remarks>
internal static class SqlServerAuditGuard
{
    /// <summary>The error number the triggers throw; <c>SqlServerErrorMap</c> turns it into SPO1381.</summary>
    internal const int ErrorNumber = 51381;

    /// <summary>The session context key that opens the guard when its value is the current transaction's id.</summary>
    internal const string PurgeKey = "spo.audit_purge";

    /// <summary>Opens the guard for the current transaction.</summary>
    internal const string EnablePurge =
        "DECLARE @t bigint = CURRENT_TRANSACTION_ID(); EXEC sp_set_session_context @key = N'" + PurgeKey + "', @value = @t";

    /// <summary>Clears the value once the transaction (or the block's savepoint) has ended.</summary>
    internal const string DisablePurge = "EXEC sp_set_session_context @key = N'" + PurgeKey + "', @value = NULL";

    /// <summary>The statements that put a guard on a system audit table.</summary>
    internal static IReadOnlyList<string> CreateStatements(SqlServerDialect dialect, SchemaTable table) =>
        table.AuditKind == AuditTableKind.None ? [] : [CreateInBatch(Definition(dialect, table))];

    internal static IEnumerable<string> RepairStatements(SqlServerDialect dialect, SchemaTable table)
    {
        yield return $"DROP TRIGGER IF EXISTS {dialect.QuoteTable(TriggerName(table))}";
        yield return CreateInBatch(Definition(dialect, table));
    }

    internal static SpoSchemaMismatchException? MapRepairPermissionError(string table, SqlException exception) =>
        exception.Errors.Cast<SqlError>().Any(static error => error.Number is 229 or 262 or 1088 or 2760 or 3701 or 15151 or 15247)
            ? new SpoSchemaMismatchException(exception, SpoSchemaMismatchKind.AuditGuardMissing, table)
            : null;

    internal static async Task<List<SchemaTable>> FindInvalidAsync(SqlConnection connection, SqlTransaction? transaction,
        SqlServerDialect dialect, IReadOnlyList<SchemaTable> tables, bool async, CancellationToken cancellationToken)
    {
        var guarded = tables.Where(static table => table.AuditKind != AuditTableKind.None).ToArray();
        var invalid = new List<SchemaTable>();
        if (guarded.Length == 0)
            return invalid;

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = CatalogSql(dialect);
        command.Parameters.Add(SqlServerCatalogNames.Bind("@tables", JsonSerializer.Serialize(guarded.Select(static table => table.Name))));
        var definitions = new Dictionary<string, string?>(StringComparer.Ordinal);
        await using (var rows = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader())
            while (async ? await rows.ReadAsync(cancellationToken) : rows.Read())
                definitions[rows.GetString(0)] = rows.IsDBNull(1) ? null : rows.GetString(1);

        foreach (var table in guarded)
        {
            // Users who can inspect the trigger's events may still lack VIEW DEFINITION on its body.
            if (!definitions.TryGetValue(table.Name, out var definition)
                || definition is not null && !SameDefinition(definition, Definition(dialect, table)))
                invalid.Add(table);
        }
        return invalid;
    }

    internal static string CatalogSql(SqlServerDialect dialect) => $"""
            SELECT names.[value], m.definition
            FROM ({SqlServerCatalogNames.Read("@tables")}) AS names
            JOIN sys.tables t ON t.name = names.[value] AND t.schema_id = SCHEMA_ID({dialect.SchemaLiteral})
            JOIN sys.triggers g ON g.parent_id = t.object_id AND g.name = N'trg_' + names.[value] + N'_guard'
            LEFT JOIN sys.sql_modules m ON m.object_id = g.object_id
            WHERE g.is_disabled = 0 AND g.is_instead_of_trigger = 0 AND g.is_not_for_replication = 0
              AND OBJECTPROPERTY(g.object_id, 'ExecIsUpdateTrigger') = 1
              AND OBJECTPROPERTY(g.object_id, 'ExecIsDeleteTrigger') = 1
              AND OBJECTPROPERTY(g.object_id, 'ExecIsInsertTrigger') = 0
            """;

    internal static bool SameDefinition(string compiled, string catalog) => Normalize(compiled) == Normalize(catalog);

    private static string Normalize(string definition) => definition.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();

    private static string TriggerName(SchemaTable table) => "trg_" + table.Name + "_guard";

    // CREATE TRIGGER must start its batch. EXEC supplies that batch in both live and script execution.
    private static string CreateInBatch(string body) => "EXEC(N'" + body.Replace("'", "''", StringComparison.Ordinal) + "')";

    private static string Definition(SqlServerDialect dialect, SchemaTable table)
    {
        var trigger = dialect.QuoteTable(TriggerName(table));
        var sealer = table.AuditKind == AuditTableKind.Entries ? SealerException(dialect, table) : string.Empty;
        return
            $"CREATE TRIGGER {trigger} ON {dialect.QuoteTable(table.Name)} AFTER UPDATE, DELETE AS\n" +
            "BEGIN\n" +
            "    SET NOCOUNT ON;\n" +
            "    IF NOT EXISTS (SELECT 1 FROM deleted) RETURN;\n" +
            $"    IF TRY_CONVERT(bigint, SESSION_CONTEXT(N'{PurgeKey}')) = CURRENT_TRANSACTION_ID() RETURN;\n" +
            sealer +
            // Safe: a table name passed the identifier rules, which allow no quote and no percent sign.
            $"    THROW {ErrorNumber.ToString(CultureInfo.InvariantCulture)}, N'Audit table {table.Name} is append-only (SPO1381)', 1;\n" +
            "END";
    }

    // Every row of the statement has to be a first assignment of seq: matched by its key, with every other column byte for byte as it was.
    // The length is compared too, because = ignores trailing spaces of text and trailing zero bytes of binary values.
    private static string SealerException(SqlServerDialect dialect, SchemaTable table)
    {
        string Q(string name) => dialect.QuoteIdentifier(name);
        var join = string.Join(" AND ", table.PrimaryKey.Select(c => $"i.{Q(c)} = d.{Q(c)}"));
        var same = string.Concat(table.Columns
            .Where(static c => !string.Equals(c.Name, AuditTables.Seq, StringComparison.Ordinal))
            .Select(c => $"\n            AND ISNULL(DATALENGTH(i.{Q(c.Name)}), -1) = ISNULL(DATALENGTH(d.{Q(c.Name)}), -1)" +
                $" AND (d.{Q(c.Name)} IS NULL OR CONVERT(varbinary(max), i.{Q(c.Name)}) = CONVERT(varbinary(max), d.{Q(c.Name)}))"));
        return
            "    IF EXISTS (SELECT 1 FROM inserted)\n" +
            "        AND (SELECT COUNT_BIG(*) FROM deleted) = (SELECT COUNT_BIG(*) FROM deleted AS d INNER JOIN inserted AS i ON " + join + "\n" +
            $"            WHERE d.{Q(AuditTables.Seq)} IS NULL AND i.{Q(AuditTables.Seq)} IS NOT NULL{same})\n" +
            "        RETURN;\n";
    }
}
