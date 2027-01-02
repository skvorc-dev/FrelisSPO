-- Frelis SPO: opt-in schema change counter for PostgreSQL
--
-- What it is for
--   With PostgreSqlProviderOptions.UseSchemaChangeCounter set to true, each ObjectSpace open reads one counter row and the state of
--   the two event triggers below instead of hashing the model's tables in the catalog. When the counter and the triggers
--   are unchanged since an open whose fingerprint the model had already checked, the fingerprint query is skipped.
--   Anything unexpected (a missing or disabled trigger, a missing counter table or row, no right to read it) makes
--   Frelis SPO fall back to the catalog fingerprint of every open; it never skips the check because of this script.
--   Frelis SPO itself never creates, changes or removes any of these objects. Only this script does.
--
-- What it creates (in the database it runs in; event triggers belong to one database)
--   schema    frelis_spo
--   table     frelis_spo.schema_change_counter   one row: the number of schema changes seen so far
--   function  frelis_spo.count_schema_change()   the event trigger function (SECURITY DEFINER, raises the counter)
--   event triggers frelis_spo_schema_change_end  (ddl_command_end) and frelis_spo_schema_change_drop (sql_drop),
--             both ENABLE ALWAYS so that sessions with session_replication_role = replica count too
--
-- Rights it needs
--   Run it as a superuser (CREATE EVENT TRIGGER needs one). The objects are owned by the role that runs it; the trigger
--   function runs as that owner, so roles that change the schema need no right on the counter table.
--   Application roles need USAGE on the schema and SELECT on the table, granted to PUBLIC below. Replace PUBLIC with
--   the application roles if you prefer; a role without the right falls back to the fingerprint.
--
-- What it refuses and repairs
--   The trigger function runs with the rights of the role that runs this script, so the script builds only on objects
--   that role owns. It stops with an error, and changes nothing, when the schema frelis_spo, the counter table or the
--   function already exists and belongs to another role: look at what is there, drop it or change its owner, and run
--   the script again. Run it again later as the same role. On the counter table it removes triggers, rules and
--   row-level security policies that are not its own, and an event trigger of its name that points elsewhere is
--   created anew. Frelis SPO trusts the counter only in exactly this form: the schema, table, function and event
--   triggers have one owner, the function is the one of this file, and the table has no trigger, rule or row-level
--   security.
--
-- What raises the counter
--   Every DDL statement that fires an event trigger, in any schema of the database, except changes that touch only
--   temporary objects. A change to a table outside the model costs one fingerprint query at the next open and nothing
--   more. Each counted statement updates the one counter row, so concurrent schema changes in this database wait for
--   each other until the first one commits.
--
-- What it cannot see
--   PostgreSQL does not fire event triggers in single-user mode, for commands on shared objects (databases, roles and
--   role memberships, tablespaces) or when a superuser sets event_triggers = off (PostgreSQL 17 and newer). Frelis SPO
--   notices a dropped, disabled or replaced trigger or function and falls back, but it cannot notice DDL run while event
--   triggers were switched off this way, and it does not notice that a role lost a membership through which it could see
--   the model's tables (its statements then fail with a permission error instead). After such maintenance raise the
--   counter by hand (statement at the end of this file).
--
-- The script is idempotent: run it again at any time to repair or update the objects.

BEGIN;

-- Build only on objects of the role that runs the script (see "What it refuses and repairs").
DO $do$
DECLARE
    me oid := (SELECT oid FROM pg_catalog.pg_roles WHERE rolname = current_user);
BEGIN
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_namespace WHERE nspname = 'frelis_spo' AND nspowner <> me) THEN
        RAISE EXCEPTION 'schema frelis_spo already exists and belongs to another role; nothing was changed'
            USING HINT = 'Check what it holds, then drop it or change its owner and run the script again.';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
               WHERE n.nspname = 'frelis_spo' AND c.relname = 'schema_change_counter' AND (c.relowner <> me OR c.relkind <> 'r')) THEN
        RAISE EXCEPTION 'frelis_spo.schema_change_counter already exists and is not a table of the role running the script; nothing was changed'
            USING HINT = 'Check it, then drop it or change its owner and run the script again.';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
               WHERE n.nspname = 'frelis_spo' AND p.proname = 'count_schema_change' AND p.proowner <> me) THEN
        RAISE EXCEPTION 'frelis_spo.count_schema_change already exists and belongs to another role; nothing was changed'
            USING HINT = 'Check it, then drop it or change its owner and run the script again.';
    END IF;
END
$do$;

CREATE SCHEMA IF NOT EXISTS frelis_spo;

-- Nobody but the owner creates objects next to the counter.
REVOKE ALL ON SCHEMA frelis_spo FROM PUBLIC;

CREATE TABLE IF NOT EXISTS frelis_spo.schema_change_counter (
    id boolean PRIMARY KEY DEFAULT true CHECK (id),
    changes bigint NOT NULL DEFAULT 0
);

-- The table carries nothing that could run code or hide the row: no trigger, no rule, no row-level security.
DO $do$
DECLARE
    found record;
BEGIN
    FOR found IN SELECT tgname FROM pg_catalog.pg_trigger
                 WHERE tgrelid = 'frelis_spo.schema_change_counter'::pg_catalog.regclass AND NOT tgisinternal LOOP
        EXECUTE pg_catalog.format('DROP TRIGGER %I ON frelis_spo.schema_change_counter', found.tgname);
    END LOOP;
    FOR found IN SELECT rulename FROM pg_catalog.pg_rewrite
                 WHERE ev_class = 'frelis_spo.schema_change_counter'::pg_catalog.regclass LOOP
        EXECUTE pg_catalog.format('DROP RULE %I ON frelis_spo.schema_change_counter', found.rulename);
    END LOOP;
    FOR found IN SELECT polname FROM pg_catalog.pg_policy
                 WHERE polrelid = 'frelis_spo.schema_change_counter'::pg_catalog.regclass LOOP
        EXECUTE pg_catalog.format('DROP POLICY %I ON frelis_spo.schema_change_counter', found.polname);
    END LOOP;
END
$do$;

ALTER TABLE frelis_spo.schema_change_counter DISABLE ROW LEVEL SECURITY;
ALTER TABLE frelis_spo.schema_change_counter NO FORCE ROW LEVEL SECURITY;
REVOKE ALL ON frelis_spo.schema_change_counter FROM PUBLIC;

INSERT INTO frelis_spo.schema_change_counter (id, changes) VALUES (true, 0) ON CONFLICT (id) DO NOTHING;

CREATE OR REPLACE FUNCTION frelis_spo.count_schema_change() RETURNS event_trigger
    LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp
AS $function$
BEGIN
    IF TG_EVENT = 'sql_drop' THEN
        -- Dropping only temporary objects changes no schema an ObjectSpace checks.
        IF EXISTS (SELECT 1 FROM pg_event_trigger_dropped_objects())
           AND NOT EXISTS (SELECT 1 FROM pg_event_trigger_dropped_objects() WHERE NOT is_temporary) THEN
            RETURN;
        END IF;
    ELSE
        -- A DROP reports its objects to sql_drop, which counts it above.
        IF TG_TAG LIKE 'DROP %' AND NOT EXISTS (SELECT 1 FROM pg_event_trigger_ddl_commands()) THEN
            RETURN;
        END IF;
        -- Creating or changing only temporary objects changes no schema an ObjectSpace checks. PostgreSQL reports them in
        -- the schema pg_temp (or pg_temp_N); no user schema may start with pg_.
        IF EXISTS (SELECT 1 FROM pg_event_trigger_ddl_commands())
           AND NOT EXISTS (SELECT 1 FROM pg_event_trigger_ddl_commands()
                           WHERE schema_name IS NULL OR schema_name !~ '^pg_(toast_)?temp(_[0-9]+)?$') THEN
            RETURN;
        END IF;
    END IF;
    UPDATE frelis_spo.schema_change_counter SET changes = changes + 1 WHERE id;
END
$function$;

REVOKE ALL ON FUNCTION frelis_spo.count_schema_change() FROM PUBLIC;

-- An event trigger of these names that is on another event, has a tag filter or calls another function is not ours: make it anew.
DO $do$
DECLARE
    ours oid := 'frelis_spo.count_schema_change()'::pg_catalog.regprocedure;
BEGIN
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_event_trigger WHERE evtname = 'frelis_spo_schema_change_end'
               AND (evtfoid <> ours OR evtevent <> 'ddl_command_end' OR evttags IS NOT NULL)) THEN
        DROP EVENT TRIGGER frelis_spo_schema_change_end;
    END IF;
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_event_trigger WHERE evtname = 'frelis_spo_schema_change_drop'
               AND (evtfoid <> ours OR evtevent <> 'sql_drop' OR evttags IS NOT NULL)) THEN
        DROP EVENT TRIGGER frelis_spo_schema_change_drop;
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_catalog.pg_event_trigger WHERE evtname = 'frelis_spo_schema_change_end') THEN
        CREATE EVENT TRIGGER frelis_spo_schema_change_end ON ddl_command_end
            EXECUTE FUNCTION frelis_spo.count_schema_change();
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_catalog.pg_event_trigger WHERE evtname = 'frelis_spo_schema_change_drop') THEN
        CREATE EVENT TRIGGER frelis_spo_schema_change_drop ON sql_drop
            EXECUTE FUNCTION frelis_spo.count_schema_change();
    END IF;
END
$do$;

-- The triggers have the owner of everything else, so one role answers for the whole counter.
ALTER EVENT TRIGGER frelis_spo_schema_change_end OWNER TO CURRENT_USER;
ALTER EVENT TRIGGER frelis_spo_schema_change_drop OWNER TO CURRENT_USER;

ALTER EVENT TRIGGER frelis_spo_schema_change_end ENABLE ALWAYS;
ALTER EVENT TRIGGER frelis_spo_schema_change_drop ENABLE ALWAYS;

GRANT USAGE ON SCHEMA frelis_spo TO PUBLIC;
GRANT SELECT ON frelis_spo.schema_change_counter TO PUBLIC;

-- Installing or repairing the triggers is itself a schema change nobody counted: raise the counter once.
UPDATE frelis_spo.schema_change_counter SET changes = changes + 1 WHERE id;

COMMIT;

-- Raise the counter by hand (after DDL run with event triggers switched off, see above):
--
--   UPDATE frelis_spo.schema_change_counter SET changes = changes + 1 WHERE id;
--
-- Removal. First set UseSchemaChangeCounter to false in the applications, or accept that they fall back to the
-- fingerprint. Drop the triggers in their own transaction first: an open that no longer sees them never reads the table,
-- so dropping the table afterwards cannot disturb an open that is running at the same moment.
--
--   DROP EVENT TRIGGER IF EXISTS frelis_spo_schema_change_end;
--   DROP EVENT TRIGGER IF EXISTS frelis_spo_schema_change_drop;
--
--   -- then, in a separate transaction:
--   DROP FUNCTION IF EXISTS frelis_spo.count_schema_change();
--   DROP TABLE IF EXISTS frelis_spo.schema_change_counter;
--   DROP SCHEMA IF EXISTS frelis_spo;
