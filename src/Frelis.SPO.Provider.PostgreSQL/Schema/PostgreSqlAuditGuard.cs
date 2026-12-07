using Frelis.SPO.Core.Audit;
using Frelis.SPO.Provider.PostgreSQL.Sql;

namespace Frelis.SPO.Provider.PostgreSQL.Schema;

/// <summary>
/// PostgreSQL append-only guard triggers on audit tables (D-92, card P1.F15.2): refuses <c>UPDATE</c> and <c>DELETE</c> unless the
/// transaction-local setting <c>spo.audit_purge</c> is <c>'on'</c>, and on <c>spo_audit</c> allows the sealer's one-time assignment of
/// <c>seq</c> when <c>OLD.seq IS NULL</c> and no other column changed.
/// </summary>
internal static class PostgreSqlAuditGuard
{
    private const string AppendOnlyFunction = "spo_audit_guard_fn";
    private const string EntrySeqFunction = "spo_audit_seq_guard_fn";

    private static readonly PostgreSqlDialect Dialect = PostgreSqlDialect.Instance;

    /// <summary>
    /// DDL statements that create the guard trigger function and attach the trigger to <paramref name="tableName"/> if it is an audit table;
    /// empty for non-audit tables.
    /// </summary>
    public static IReadOnlyList<string> CreateStatements(string tableName)
    {
        var kind = AuditTables.KindOf(tableName);
        if (kind == AuditTableKind.None)
            return [];

        var quotedTable = Dialect.QuoteIdentifier(tableName);
        var triggerName = Dialect.QuoteIdentifier("trg_" + tableName + "_guard");

        if (kind == AuditTableKind.Entries)
        {
            var fn = Dialect.QuoteIdentifier(EntrySeqFunction);
            return
            [
                $"""
                CREATE OR REPLACE FUNCTION {fn}() RETURNS trigger AS $spo$
                BEGIN
                    IF current_setting('spo.audit_purge', true) = 'on' THEN
                        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
                        RETURN NEW;
                    END IF;
                    IF TG_OP = 'UPDATE' AND OLD.seq IS NULL AND NEW.seq IS NOT NULL
                        AND NEW.id IS NOT DISTINCT FROM OLD.id
                        AND NEW.occurred_at IS NOT DISTINCT FROM OLD.occurred_at
                        AND NEW.actor IS NOT DISTINCT FROM OLD.actor
                        AND NEW.kind IS NOT DISTINCT FROM OLD.kind
                        AND NEW.entry_hash IS NOT DISTINCT FROM OLD.entry_hash
                        AND NEW.transaction_id IS NOT DISTINCT FROM OLD.transaction_id THEN
                        RETURN NEW;
                    END IF;
                    RAISE EXCEPTION 'Audit table % is append-only (SPO1381)', TG_TABLE_NAME;
                END;
                $spo$ LANGUAGE plpgsql
                """,
                $"DROP TRIGGER IF EXISTS {triggerName} ON {quotedTable}",
                $"CREATE TRIGGER {triggerName} BEFORE UPDATE OR DELETE ON {quotedTable} FOR EACH ROW EXECUTE FUNCTION {fn}()",
            ];
        }
        else
        {
            var fn = Dialect.QuoteIdentifier(AppendOnlyFunction);
            return
            [
                $"""
                CREATE OR REPLACE FUNCTION {fn}() RETURNS trigger AS $spo$
                BEGIN
                    IF current_setting('spo.audit_purge', true) = 'on' THEN
                        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
                        RETURN NEW;
                    END IF;
                    RAISE EXCEPTION 'Audit table % is append-only (SPO1381)', TG_TABLE_NAME;
                END;
                $spo$ LANGUAGE plpgsql
                """,
                $"DROP TRIGGER IF EXISTS {triggerName} ON {quotedTable}",
                $"CREATE TRIGGER {triggerName} BEFORE UPDATE OR DELETE ON {quotedTable} FOR EACH ROW EXECUTE FUNCTION {fn}()",
            ];
        }
    }
}
