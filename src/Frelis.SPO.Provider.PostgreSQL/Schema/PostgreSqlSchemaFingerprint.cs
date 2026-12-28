using System.Globalization;
using Npgsql;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Provider.PostgreSQL.Schema;

/// <summary>
/// The schema token of a PostgreSQL connection: one catalog query that hashes exactly what <see cref="PostgreSqlSchemaInitializer"/> compares
/// for the model's tables, so the model can skip the full check while nothing it compares has changed.
/// </summary>
/// <remarks>
/// <para>
/// PostgreSQL has no schema change counter. The query reads only system catalogs that every role can read, needs no extra rights, creates
/// nothing and is not prepared (an application's own Npgsql auto-prepare setting applies to it like to any other statement). It covers, per model table in the current schema: the table's identity (oid) and visibility as
/// the check lists tables, and per column its name, position, type (with modifier, the base type of a domain and the type names), collation (D-154), nullability,
/// default, identity and generated state, and the primary key; and every index of those tables that has the name of an index of the model,
/// by name, columns, uniqueness and condition; and every foreign key of those tables, by its columns and the table and columns it refers to,
/// which the check compares in tenant mode (card P1.F10.4b). It also covers the model's audit guards and their functions.
/// </para>
/// <para>
/// It returns <see langword="null"/>, so the full check runs at every open, for <see cref="SpoSchemaMode.RequireCurrent"/> and
/// <see cref="SpoSchemaMode.Migrate"/> (they read the history rows, which the catalog does not show) and when a model table is missing.
/// </para>
/// </remarks>
internal static class PostgreSqlSchemaFingerprint
{
    // Values only from the catalog; the table names and the index names are one text[] parameter each, so the statement holds no name (security rule). The visibility
    // test is the one information_schema.tables applies, which the check uses to list tables; written out, it plans in half the time.
    // A domain's base type cannot change, so the type oid with both type names covers what the check compares without joining pg_type.
    internal const string Sql =
        "SELECT current_database()::text, current_schema()::text, count(DISTINCT c.oid)::int, " +
        "encode(sha256(convert_to(COALESCE(string_agg(" +
        "c.oid::text || '|' || c.relname::text || '|' || a.attnum::text || '|' || a.attname::text || '|' || a.atttypid::text || '|' || " +
        "format_type(a.atttypid, a.atttypmod) || '|' || " +
        "format_type(COALESCE(NULLIF((SELECT t.typbasetype FROM pg_type t WHERE t.oid = a.atttypid), 0), a.atttypid), NULL) || '|' || " +
        "a.attnotnull::text || '|' || a.attcollation::text || '|' || a.attidentity::text || '|' || a.attgenerated::text || '|' || a.atthasdef::text || '|' || " +
        "COALESCE((SELECT i.indkey::text FROM pg_index i WHERE i.indrelid = c.oid AND i.indisprimary), ''), ';' ORDER BY c.relname, a.attnum), '') || '#' || " +
        // The model's indexes, by name, read once (the subquery does not depend on a row): CheckOnly compares them (D-130). An index
        // the model does not have takes no part, as in the check.
        "COALESCE((SELECT string_agg(ic.relname::text || '|' || i.indrelid::text || '|' || i.indkey::text || '|' || i.indisunique::text || '|' || " +
        "i.indcollation::text || '|' || COALESCE((SELECT jsonb_agg(jsonb_build_array(ns.nspname, col.collname) ORDER BY k.ord)::text " +
        "FROM unnest(i.indcollation::oid[]) WITH ORDINALITY AS k(collation_oid, ord) " +
        "LEFT JOIN pg_collation col ON col.oid = k.collation_oid LEFT JOIN pg_namespace ns ON ns.oid = col.collnamespace), '') || '|' || " +
        "COALESCE(pg_get_expr(i.indpred, i.indrelid), ''), ';' ORDER BY ic.relname) " +
        "FROM pg_index i JOIN pg_class ic ON ic.oid = i.indexrelid JOIN pg_class tc ON tc.oid = i.indrelid " +
        "WHERE tc.relnamespace = to_regnamespace(current_schema()) AND tc.relname::text = ANY(@tables::text[]) AND ic.relname::text = ANY(@indexes::text[])), '') || '#' || " +
        // The foreign keys of the model's tables, read once: CheckOnly compares them by shape in tenant mode (card P1.F10.4b). The referred
        // table is its oid, which a dropped and created table changes; the columns are attribute numbers, whose names the columns above cover.
        "COALESCE((SELECT string_agg(k.conrelid::text || '|' || k.conkey::text || '|' || k.confrelid::text || '|' || k.confkey::text, ';' " +
        "ORDER BY k.conrelid, k.conkey::text, k.confrelid, k.confkey::text) " +
        "FROM pg_constraint k JOIN pg_class kc ON kc.oid = k.conrelid " +
        "WHERE k.contype = 'f' AND kc.relnamespace = to_regnamespace(current_schema()) AND kc.relname::text = ANY(@tables::text[])), '') || '#' || " +
        "COALESCE((SELECT jsonb_agg(jsonb_build_array(audit_table.relname, g.tgname, g.tgenabled, g.tgtype, g.tgqual::text, " +
        "g.tgnargs, g.tgattr::text, n.nspname, p.proname, p.prosrc) ORDER BY audit_table.relname, g.tgname)::text " +
        "FROM pg_trigger g JOIN pg_class audit_table ON audit_table.oid = g.tgrelid JOIN pg_proc p ON p.oid = g.tgfoid " +
        "JOIN pg_namespace n ON n.oid = p.pronamespace " +
        "WHERE audit_table.relnamespace = to_regnamespace(current_schema()) AND audit_table.relname::text = ANY(@auditTables::text[]) " +
        "AND g.tgname::text = ANY(@auditGuards::text[]) AND NOT g.tgisinternal), ''), 'UTF8')), 'hex') " +
        "FROM pg_class c " +
        "JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped " +
        "WHERE c.relnamespace = to_regnamespace(current_schema()) AND c.relkind IN ('r', 'p', 'v') AND c.relname::text = ANY(@tables::text[]) " +
        "AND (pg_has_role(c.relowner, 'USAGE') OR has_table_privilege(c.oid, 'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER') " +
        "OR has_any_column_privilege(c.oid, 'SELECT, INSERT, UPDATE, REFERENCES'))";

    /// <summary>Reads the fingerprint of the model's tables, or <see langword="null"/> when it cannot stand for the check.</summary>
    public static string? Read(NpgsqlConnection connection, NpgsqlTransaction? transaction, SchemaModel model, SpoSchemaMode mode)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(model);
        if (!Covers(model, mode))
            return null;
        var tables = TableNames(model);

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = Sql;
        command.Parameters.Add(new NpgsqlParameter("tables", tables));
        command.Parameters.Add(new NpgsqlParameter("indexes", IndexNames(model)));
        AddAuditParameters(command, model);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Token(connection, reader, 0, tables.Length) : null;
    }

    /// <summary>The modes a fingerprint can stand for; the others read history rows the catalog does not show.</summary>
    internal static bool Covers(SpoSchemaMode mode) => mode is SpoSchemaMode.CreateOrCheck or SpoSchemaMode.CheckOnly;

    /// <summary>
    /// Whether a fingerprint can stand for the check of <paramref name="model"/>: in the modes of <see cref="Covers(SpoSchemaMode)"/>, in
    /// tenant mode too, since the hash covers the foreign keys its check compares (card P1.F10.4b).
    /// </summary>
    internal static bool Covers(SchemaModel model, SpoSchemaMode mode)
    {
        ArgumentNullException.ThrowIfNull(model);
        // D-135: the statement looks at the current schema only, so a model with a table elsewhere is checked in full every time.
        // A replaced default still has atthasdef. Models that declare expression defaults use the full catalog check.
        return Covers(mode) && model.Tables.All(static t => t.Schema is null)
            && (mode != SpoSchemaMode.CheckOnly || model.Tables.All(static t => t.Columns.All(static c => c.DefaultExpression is null)))
            && model.ExistingViews.All(static view => view.Table.Schema is null);
    }

    /// <summary>The distinct table and view names of the model: the value of the <c>@tables</c> parameter of <see cref="Sql"/>.</summary>
    internal static string[] TableNames(SchemaModel model) =>
        model.Tables.Select(t => t.Name).Concat(model.ViewsToCheck.Select(v => v.Name)).Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>The distinct index names of the model: the value of the <c>@indexes</c> parameter of <see cref="Sql"/>.</summary>
    internal static string[] IndexNames(SchemaModel model) =>
        model.Tables.SelectMany(t => t.Indexes).Select(i => i.Name).Distinct(StringComparer.Ordinal).ToArray();

    internal static void AddAuditParameters(NpgsqlCommand command, SchemaModel model)
    {
        var auditTables = model.Tables.Where(static table => table.AuditKind != AuditTableKind.None).ToArray();
        command.Parameters.Add(new NpgsqlParameter("auditTables", auditTables.Select(static table => table.Name).ToArray()));
        command.Parameters.Add(new NpgsqlParameter("auditGuards", auditTables.SelectMany(PostgreSqlAuditGuard.NamesOf).Distinct(StringComparer.Ordinal).ToArray()));
    }

    /// <summary>Builds the token from the four columns of <see cref="Sql"/>, starting at <paramref name="offset"/>.</summary>
    internal static string? Token(NpgsqlConnection connection, NpgsqlDataReader reader, int offset, int tableCount)
    {
        // A missing model table means the check fails or creates the schema; that state is never one to skip.
        if (reader.IsDBNull(offset) || reader.IsDBNull(offset + 1) || reader.GetInt32(offset + 2) != tableCount)
            return null;
        return string.Join('|', connection.DataSource, reader.GetString(offset), reader.GetString(offset + 1),
            reader.GetInt32(offset + 2).ToString(CultureInfo.InvariantCulture), reader.GetString(offset + 3));
    }
}
