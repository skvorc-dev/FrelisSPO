using System.Globalization;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Provider.SqlServer.Sql;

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
/// <para>The columns compared are those the table is created with; a migration of FrankenSPO's own that changes the columns of
/// <c>spo_audit</c> has to create the trigger again.</para>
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

    /// <summary>The statements that put the guard on <paramref name="table"/> if it is an audit table; empty for other tables.</summary>
    public static IReadOnlyList<string> CreateStatements(SqlServerDialect dialect, SchemaTable table)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(table);
        var kind = AuditTables.KindOf(table.Name);
        if (kind == AuditTableKind.None)
            return [];

        var trigger = dialect.QuoteTable("trg_" + table.Name + "_guard");
        var sealer = kind == AuditTableKind.Entries ? SealerException(dialect, table) : string.Empty;
        var body =
            $"CREATE TRIGGER {trigger} ON {dialect.QuoteTable(table.Name)} AFTER UPDATE, DELETE AS\n" +
            "BEGIN\n" +
            "    SET NOCOUNT ON;\n" +
            "    IF NOT EXISTS (SELECT 1 FROM deleted) RETURN;\n" +
            $"    IF TRY_CONVERT(bigint, SESSION_CONTEXT(N'{PurgeKey}')) = CURRENT_TRANSACTION_ID() RETURN;\n" +
            sealer +
            // Safe: a table name passed the identifier rules, which allow no quote and no percent sign.
            $"    THROW {ErrorNumber.ToString(CultureInfo.InvariantCulture)}, N'Audit table {table.Name} is append-only (SPO1381)', 1;\n" +
            "END";
        // CREATE TRIGGER has to be alone in its batch; as the text of EXEC it is, also inside a migration script.
        return ["EXEC(N'" + body.Replace("'", "''", StringComparison.Ordinal) + "')"];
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
