using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Npgsql;

namespace Frelis.SPO.Provider.PostgreSQL.Schema;

/// <summary>Creates and checks the append-only guards on PostgreSQL audit tables.</summary>
internal static class PostgreSqlAuditGuard
{
    private static readonly PostgreSqlDialect Dialect = PostgreSqlDialect.Instance;

    private static readonly Trigger AppendOnly = new("guard", "spo_audit_guard_fn", "UPDATE OR DELETE", "ROW", 27,
        """
        BEGIN
            IF current_setting('spo.audit_purge', true) = 'on' THEN
                IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
                RETURN NEW;
            END IF;
            RAISE EXCEPTION 'Audit table % is append-only (SPO1381)', TG_TABLE_NAME;
        END;
        """);

    private static readonly Trigger EntrySequence = new("guard", "spo_audit_seq_guard_fn", "UPDATE OR DELETE", "ROW", 27,
        """
        BEGIN
            IF current_setting('spo.audit_purge', true) = 'on' THEN
                IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
                RETURN NEW;
            END IF;
            IF TG_OP = 'UPDATE' AND OLD.seq IS NULL AND NEW.seq IS NOT NULL
                AND to_jsonb(NEW) - 'seq' = to_jsonb(OLD) - 'seq' THEN
                RETURN NEW;
            END IF;
            RAISE EXCEPTION 'Audit table % is append-only (SPO1381)', TG_TABLE_NAME;
        END;
        """);

    private static readonly Trigger Truncate = new("truncate_guard", "spo_audit_truncate_guard_fn", "TRUNCATE", "STATEMENT", 34,
        """
        BEGIN
            RAISE EXCEPTION 'Audit table % is append-only (SPO1381)', TG_TABLE_NAME;
        END;
        """);

    private static IReadOnlyList<Trigger> Required(AuditTableKind kind) => kind switch
    {
        AuditTableKind.Entries => [EntrySequence, Truncate],
        AuditTableKind.AppendOnly => [AppendOnly, Truncate],
        _ => [],
    };

    internal static IEnumerable<string> NamesOf(SchemaTable table)
    {
        foreach (var guard in Required(table.AuditKind))
        {
            yield return guard.Name(table.Name);
            if (guard.LegacyName(table.Name) is { } legacy)
                yield return legacy;
        }
    }

    internal static IReadOnlyList<string> CreateStatements(string table, AuditTableKind kind) =>
        [.. Required(kind).SelectMany(trigger => trigger.Install(table))];

    internal static SpoSchemaMismatchException? MapRepairPermissionError(string table, PostgresException exception) =>
        exception.SqlState == PostgresErrorCodes.InsufficientPrivilege
            ? new SpoSchemaMismatchException(exception, SpoSchemaMismatchKind.AuditGuardMissing, table)
            : null;

    internal static async Task<List<(string Table, Trigger Guard)>> FindInvalidAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, IReadOnlyList<SchemaTable> tables, bool async, CancellationToken cancellationToken)
    {
        var guarded = tables.Where(static table => table.AuditKind != AuditTableKind.None).ToArray();
        var invalid = new List<(string, Trigger)>();
        if (guarded.Length == 0)
            return invalid;

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT names.table_name, t.tgname::text, t.tgtype, p.proname::text, p.prosrc
            FROM unnest(@tables) AS names(table_name)
            JOIN pg_class c ON c.oid = to_regclass(names.table_name)
            JOIN pg_trigger t ON t.tgrelid = c.oid
            JOIN pg_proc p ON p.oid = t.tgfoid AND p.pronamespace = c.relnamespace
            WHERE NOT t.tgisinternal AND t.tgenabled IN ('O', 'A')
                AND t.tgqual IS NULL AND t.tgnargs = 0 AND t.tgattr::text = ''
            """;
        command.Parameters.AddWithValue("tables", guarded.Select(table => Dialect.QuoteTable(table.Name)).ToArray());
        var definitions = new Dictionary<(string Table, string Trigger), (short Type, string Function, string Body)>();
        await using (var rows = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader())
            while (async ? await rows.ReadAsync(cancellationToken) : rows.Read())
                definitions[(rows.GetString(0), rows.GetString(1))] = (rows.GetInt16(2), rows.GetString(3), rows.GetString(4));

        foreach (var table in guarded)
        {
            var quoted = Dialect.QuoteTable(table.Name);
            foreach (var guard in Required(table.AuditKind))
            {
                if (!Matches(guard.Name(table.Name)) && !(guard.LegacyName(table.Name) is { } legacy && Matches(legacy)))
                    invalid.Add((table.Name, guard));

                bool Matches(string name) => definitions.TryGetValue((quoted, name), out var actual)
                    && actual.Type == guard.Type && actual.Function == guard.Function
                    && guard.MatchesBody(actual.Body);
            }
        }
        return invalid;
    }

    internal sealed record Trigger(string Suffix, string Function, string Events, string Level, short Type, string Body)
    {
        internal bool MatchesBody(string definition) => Normalize(definition) == Normalize(Body);

        private static string Normalize(string definition) => definition.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();

        internal string Name(string table) => SchemaNames.Constraint("trg", table, [Suffix], Dialect.MaxIdentifierLength);

        internal string? LegacyName(string table)
        {
            // Only the row guard predates the identifier shortening convention.
            if (Suffix != "guard")
                return null;
            var name = "trg_" + QualifiedName.Bare(table) + "_guard";
            return name.Length <= Dialect.MaxIdentifierLength ? null : name[..Dialect.MaxIdentifierLength];
        }

        internal IEnumerable<string> Install(string table)
        {
            var quoted = Dialect.QuoteTable(table);
            var name = Name(table);
            var trigger = Dialect.QuoteIdentifier(name);
            var function = Dialect.QuoteIdentifier(Function);
            yield return $"CREATE OR REPLACE FUNCTION {function}() RETURNS trigger AS $spo$\n{Body}\n$spo$ LANGUAGE plpgsql";
            if (LegacyName(table) is { } legacy && legacy != name)
                yield return $"DROP TRIGGER IF EXISTS {Dialect.QuoteIdentifier(legacy)} ON {quoted}";
            yield return $"DROP TRIGGER IF EXISTS {trigger} ON {quoted}";
            yield return $"CREATE TRIGGER {trigger} BEFORE {Events} ON {quoted} FOR EACH {Level} EXECUTE FUNCTION {function}()";
        }
    }
}
