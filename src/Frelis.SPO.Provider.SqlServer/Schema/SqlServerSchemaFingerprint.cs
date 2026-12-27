using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.SqlServer.Sql;

namespace Frelis.SPO.Provider.SqlServer.Schema;

/// <summary>
/// The schema token of a SQL Server connection: one catalog query that hashes what <see cref="SqlServerSchemaCheck"/> compares for the
/// model's tables, so the model can skip the full check at an open while nothing it compares has changed (D-117, D-122).
/// </summary>
/// <remarks>
/// It reads <c>sys.tables</c> and <c>sys.columns</c> of the provider's schema, creates nothing and needs no extra right. Per model
/// table it covers the table's identity and its modify date (which also moves when an index of the table is created or altered), and
/// per column the name, position, type, sizes, collation, nullability, default, identity and computed state. Adding or dropping a
/// foreign key alters its table and so moves the modify date too, which covers the foreign keys tenant mode checks (card P1.F10.3a). It also covers audit guard state, events and definition. It returns
/// <see langword="null"/>, so the full check runs, for the migration modes and when a model table is missing.
/// </remarks>
internal static class SqlServerSchemaFingerprint
{
    private const string FingerprintRows =
        "STRING_AGG(CONVERT(nvarchar(max), CONCAT(" +
        "t.object_id, '|', t.name, '|', CONVERT(char(27), t.modify_date, 126), '|', c.column_id, '|', c.name, '|', c.system_type_id, '|', c.max_length, '|', " +
        "c.precision, '|', c.scale, '|', c.collation_name, '|', c.is_nullable, '|', c.default_object_id, '|', c.is_identity, '|', c.is_computed)), ';') " +
        "WITHIN GROUP (ORDER BY t.name, c.column_id)";

    public static string Sql(SqlServerDialect dialect, bool auditGuards = false)
    {
        var payload = auditGuards ? $"CONCAT({FingerprintRows}, N'#', ({AuditGuardPayload(dialect)}))" : FingerprintRows;
        return $"SELECT DB_NAME(), COUNT(DISTINCT t.object_id), CONVERT(char(64), HASHBYTES('SHA2_256', {payload}), 2) " +
            "FROM sys.objects t JOIN sys.columns c ON c.object_id = t.object_id " +
            $"WHERE t.type IN ('U', 'V') AND t.schema_id = SCHEMA_ID({dialect.SchemaLiteral}) AND t.name IN ({SqlServerCatalogNames.Read("@tables")})";
    }

    private static string AuditGuardPayload(SqlServerDialect dialect) =>
        "SELECT a.[value] AS [table], g.name, g.is_disabled, g.is_instead_of_trigger, g.is_not_for_replication, m.definition, " +
        "OBJECTPROPERTY(g.object_id, 'ExecIsUpdateTrigger') AS [updates], OBJECTPROPERTY(g.object_id, 'ExecIsDeleteTrigger') AS [deletes], " +
        "OBJECTPROPERTY(g.object_id, 'ExecIsInsertTrigger') AS [inserts] " +
        $"FROM ({SqlServerCatalogNames.Read("@auditTables")}) a " +
        $"JOIN sys.tables audit_table ON audit_table.name = a.[value] AND audit_table.schema_id = SCHEMA_ID({dialect.SchemaLiteral}) " +
        "JOIN sys.triggers g ON g.parent_id = audit_table.object_id AND g.name = N'trg_' + a.[value] + N'_guard' " +
        "LEFT JOIN sys.sql_modules m ON m.object_id = g.object_id " +
        "ORDER BY a.[value], g.name FOR JSON PATH, INCLUDE_NULL_VALUES";

    /// <summary>Reads the fingerprint of the model's tables and views, or <see langword="null"/> when it cannot stand for the check.</summary>
    public static string? Read(SqlConnection connection, SqlTransaction? transaction, SchemaModel model, SpoSchemaMode mode, SqlServerDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(model);
        if (!Covers(mode))
            return null;
        var tables = model.Tables.Select(t => t.Name).Concat(model.ViewsToCheck.Select(v => v.Name)).Distinct(StringComparer.Ordinal).ToArray();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var auditTables = model.Tables.Where(static table => table.AuditKind != AuditTableKind.None).Select(static table => table.Name).ToArray();
        command.CommandText = Sql(dialect, auditTables.Length != 0);
        command.Parameters.Add(SqlServerCatalogNames.Bind("@tables", JsonSerializer.Serialize(tables)));
        if (auditTables.Length != 0)
            command.Parameters.Add(SqlServerCatalogNames.Bind("@auditTables", JsonSerializer.Serialize(auditTables)));
        using var reader = command.ExecuteReader();
        // A missing model table means the check fails or creates the schema; that state is never one to skip.
        if (!reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(2) || reader.GetInt32(1) != tables.Length)
            return null;
        return string.Join('|', connection.DataSource, reader.GetString(0), dialect.SchemaName,
            reader.GetInt32(1).ToString(CultureInfo.InvariantCulture), reader.GetString(2));
    }

    /// <summary>The modes a fingerprint can stand for; the others read history rows the catalog does not show.</summary>
    internal static bool Covers(SpoSchemaMode mode) => mode is SpoSchemaMode.CreateOrCheck or SpoSchemaMode.CheckOnly;
}
