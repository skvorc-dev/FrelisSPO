using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Npgsql;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Provider.PostgreSQL.Schema;

/// <summary>
/// The opt-in schema change counter (D-117 (3)): a cheaper first step in front of <see cref="PostgreSqlSchemaFingerprint"/>. Each open reads
/// the counter row of <c>docs/sql/postgresql-schema-change-counter.sql</c> and the state of its event triggers; when that state equals the
/// one this model saw last for the same database, schema and role, the fingerprint query is skipped and the fingerprint read with that
/// state is returned.
/// </summary>
/// <remarks>
/// <para>
/// The token handed to the model is always the fingerprint, so the model's record of checked schemas, its before-and-after rule and its
/// separation of schema modes stay exactly those of the fingerprint. The counter only decides whether the fingerprint must be read again.
/// </para>
/// <para>
/// Fail closed: the state is <see langword="null"/>, and the plain fingerprint is read, unless the counter is exactly what the script
/// leaves (see <see cref="Trusted"/>): both event triggers on their own events, enabled <c>ALWAYS</c> with no tag filter and calling the
/// script's function; that function with the script's body, <c>SECURITY DEFINER</c> and its pinned search path; one owner for triggers,
/// function, table and schema; a plain table without triggers, rules or row-level security that holds exactly one row the current role
/// may read. The state includes the oid and <c>xmin</c> of both triggers, of the function and of the counter row, so disabling and
/// re-enabling a trigger, replacing the function or editing the counter by hand all count as a change. A state is
/// remembered only together with a fingerprint read in the same statement, under one snapshot, so a remembered fingerprint is never
/// older than its state.
/// </para>
/// <para>
/// The statement reads system catalogs and names the counter table only inside <c>query_to_xml</c>, which runs only when the table exists
/// and the role may read it. A missing script or a missing right therefore raises no error (which would abort the application's
/// transaction). An error is still possible when the table is dropped during the statement: without a transaction of the application
/// the plain fingerprint is read instead; inside one the error stands and the open fails. Frelis SPO creates nothing.
/// </para>
/// <para>
/// What the counter cannot see is in the script's header: PostgreSQL fires no event trigger for commands on shared objects (roles and
/// their memberships), in single-user mode, or with <c>event_triggers = off</c>.
/// </para>
/// </remarks>
internal static class PostgreSqlSchemaChangeCounter
{
    internal const string SchemaName = "frankenspo";
    internal const string TableName = "schema_change_counter";
    internal const string FunctionName = "count_schema_change";
    internal const string EndTrigger = "frankenspo_schema_change_end";
    internal const string DropTrigger = "frankenspo_schema_change_drop";

    /// <summary>
    /// The MD5 of the body of <c>frankenspo.count_schema_change()</c> in <c>docs/sql/postgresql-schema-change-counter.sql</c>, without
    /// carriage returns. A function with another body is not the script's function, whatever its name; a test keeps both in step.
    /// </summary>
    internal const string FunctionBodyHash = "392cc94eeb1b56b9096b89f0ffe28a5a";

    /// <summary>The settings the script gives the function; without the pinned search path its names could be redirected.</summary>
    internal const string FunctionSettings = "search_path=pg_catalog, pg_temp";

    // Every name is a constant of this class and the statement has no parameter. Three scalar subqueries keep the plan trivial; whether
    // the counter can be trusted is decided here in code (Trusted), from the raw catalog values. The table subquery returns nothing, and
    // so never reads the table, unless it is a plain table the role may read, without row-level security, triggers or rules.
    private const string StateColumns =
        "current_database()::text, current_schema()::text, current_user::text, " +
        "(SELECT string_agg(e.evtname::text || ':' || e.evtevent::text || ':' || e.evtenabled::text || ':' || (e.evttags IS NULL)::text || ':' || " +
        "e.evtfoid::text || ':' || e.evtowner::text || ':' || e.oid::text || ':' || e.xmin::text, ',' ORDER BY e.evtname) " +
        "FROM pg_event_trigger e WHERE e.evtname IN ('" + EndTrigger + "', '" + DropTrigger + "')), " +
        "(SELECT p.oid::text || ':' || p.proowner::text || ':' || p.prosecdef::text || ':' || md5(replace(p.prosrc, chr(13), '')) || ':' || " +
        "p.xmin::text || ':' || COALESCE(array_to_string(p.proconfig, ','), '') FROM pg_proc p " +
        "WHERE p.pronamespace = to_regnamespace('" + SchemaName + "') AND p.proname = '" + FunctionName + "' AND p.pronargs = 0), " +
        "(SELECT c.oid::text || ':' || c.relowner::text || ':' || (SELECT n.nspowner FROM pg_namespace n WHERE n.oid = c.relnamespace)::text || ':' || " +
        "query_to_xml('SELECT xmin, * FROM " + SchemaName + "." + TableName + "', false, false, '')::text " +
        "FROM pg_class c WHERE c.relnamespace = to_regnamespace('" + SchemaName + "') AND c.relname = '" + TableName + "' AND c.relkind = 'r' " +
        "AND NOT c.relrowsecurity AND NOT c.relforcerowsecurity " +
        "AND NOT EXISTS (SELECT 1 FROM pg_trigger t WHERE t.tgrelid = c.oid) AND NOT EXISTS (SELECT 1 FROM pg_rewrite r WHERE r.ev_class = c.oid) " +
        "AND has_schema_privilege(c.relnamespace, 'USAGE') AND has_table_privilege(c.oid, 'SELECT'))";

    /// <summary>The statement of an open whose counter state is expected to be known: the state alone.</summary>
    internal const string StateSql = "SELECT " + StateColumns;

    /// <summary>The statement after a changed state: the state and the fingerprint under one snapshot.</summary>
    internal const string StateAndFingerprintSql = "SELECT " + StateColumns + ", f.* FROM (" + PostgreSqlSchemaFingerprint.Sql + ") f";

    private const int StateColumnCount = 6;
    private const int MaxRemembered = 1024;

    // Per model, then per data source, database, schema and role: the last counter state seen and the fingerprint read with it.
    private static readonly ConditionalWeakTable<SchemaModel, ConcurrentDictionary<string, Remembered>> Seen = new();

    private sealed record Remembered(string State, string Fingerprint);

    /// <summary>Reads the fingerprint of the model's tables, from memory when the counter is unchanged; see the class remarks.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction the statements join, or <see langword="null"/>.</param>
    /// <param name="model">The schema whose tables the fingerprint covers.</param>
    /// <param name="mode">The schema mode of the open.</param>
    /// <param name="fromCounter">True when the counter was unchanged and the fingerprint query was skipped.</param>
    public static string? Read(NpgsqlConnection connection, NpgsqlTransaction? transaction, SchemaModel model, SpoSchemaMode mode, out bool fromCounter)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(model);
        fromCounter = false;
        if (!PostgreSqlSchemaFingerprint.Covers(model, mode))
            return null;
        var seen = Seen.GetValue(model, _ => new ConcurrentDictionary<string, Remembered>(StringComparer.Ordinal));

        try
        {
            string? state;
            string key;
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = StateSql;
                using var reader = command.ExecuteReader();
                if (!reader.Read())
                    return null;
                state = State(reader, out key);
            }

            if (state is not null)
            {
                if (seen.TryGetValue(Key(connection, key), out var known) && string.Equals(known.State, state, StringComparison.Ordinal))
                {
                    fromCounter = true;
                    return known.Fingerprint;
                }

                var tables = PostgreSqlSchemaFingerprint.TableNames(model);
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = StateAndFingerprintSql;
                command.Parameters.Add(new NpgsqlParameter("tables", tables));
                command.Parameters.Add(new NpgsqlParameter("indexes", PostgreSqlSchemaFingerprint.IndexNames(model)));
                PostgreSqlSchemaFingerprint.AddAuditParameters(command, model);
                using var reader = command.ExecuteReader();
                if (!reader.Read())
                    return null;
                state = State(reader, out key);
                var fingerprint = PostgreSqlSchemaFingerprint.Token(connection, reader, StateColumnCount, tables.Length);
                if (state is not null && fingerprint is not null)
                {
                    if (seen.Count >= MaxRemembered)
                        seen.Clear();
                    seen[Key(connection, key)] = new Remembered(state, fingerprint);
                }

                return fingerprint;
            }
        }
        catch (PostgresException) when (transaction is null)
        {
            // Only when the counter table is dropped or changed during the statement. Nothing of the application is aborted here, so the
            // plain fingerprint below still answers; inside the application's transaction the error stands and the open fails.
        }

        return PostgreSqlSchemaFingerprint.Read(connection, transaction, model, mode);
    }

    private static string Key(NpgsqlConnection connection, string scope) => connection.DataSource + "|" + scope;

    // The state of the six leading columns, or null when the counter cannot be trusted. The scope (database, schema, role) is part of the
    // remembered key: the fingerprint depends on the schema and on what the role may see.
    private static string? State(NpgsqlDataReader reader, out string scope)
    {
        scope = reader.GetString(0) + "|" + (reader.IsDBNull(1) ? string.Empty : reader.GetString(1)) + "|" + reader.GetString(2);
        if (reader.IsDBNull(3) || reader.IsDBNull(4) || reader.IsDBNull(5))
            return null;
        var triggers = reader.GetString(3);
        var function = reader.GetString(4);
        var counter = reader.GetString(5);
        return Trusted(triggers, function, counter) ? triggers + "|" + function + "|" + counter : null;
    }

    /// <summary>
    /// True when the raw catalog values show the counter exactly as the script leaves it: both triggers on their events, enabled
    /// <c>ALWAYS</c> without a tag filter and calling the script's function; that function with the script's body, <c>SECURITY DEFINER</c>
    /// and the pinned search path; one owner for the triggers, the function, the table and the schema; and exactly one counter row.
    /// </summary>
    /// <remarks>
    /// One owner matters because the function runs with its owner's rights and writes the table: a table or schema of another role
    /// could carry that role's code or be swapped by it. The body hash matters because a function of the right name that counts nothing
    /// would keep the counter still while the schema changes.
    /// </remarks>
    internal static bool Trusted(string triggers, string function, string counter)
    {
        // oid:owner:security definer:body hash:xmin:settings (the settings last: they may contain a colon)
        var functionFields = function.Split(':', 6);
        if (functionFields.Length != 6 || functionFields[2] != "true" || functionFields[3] != FunctionBodyHash || functionFields[5] != FunctionSettings)
            return false;
        var (functionOid, owner) = (functionFields[0], functionFields[1]);
        // oid:table owner:schema owner:rows as XML
        var counterFields = counter.Split(':', 4);
        if (counterFields.Length != 4 || counterFields[1] != owner || counterFields[2] != owner)
            return false;
        var rows = counterFields[3];
        // Ordered by name: the drop trigger first.
        var parts = triggers.Split(',');
        return parts.Length == 2
            && TriggerTrusted(parts[0], DropTrigger, "sql_drop", functionOid, owner)
            && TriggerTrusted(parts[1], EndTrigger, "ddl_command_end", functionOid, owner)
            && Count(rows, "<row>") == 1
            && Count(rows, "<changes>") == 1
            && Count(rows, "<xmin>") == 1;
    }

    // name:event:enabled:no-tag-filter:function-oid:owner:oid:xmin
    private static bool TriggerTrusted(string trigger, string name, string @event, string functionOid, string owner)
    {
        var fields = trigger.Split(':');
        return fields.Length == 8
            && fields[0] == name
            && fields[1] == @event
            && fields[2] == "A"
            && fields[3] == "true"
            && functionOid.Length > 0
            && fields[4] == functionOid
            && fields[5] == owner;
    }

    private static int Count(string text, string value)
    {
        var count = 0;
        for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
