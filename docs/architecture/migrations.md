# Schema migrations

**Status: tested** on SQLite and PostgreSQL for snapshots, the history table, authoring, the operations, the runner
(`Migrate`, `ApplyMigrations`, `RequireCurrent`), adoption of an existing database, squash points and the replay
helper, and for the migration scaffolder, which writes the C# migration and the provider's SQL script from the
snapshot diff. The administrator API exports pending migrations from the database’s current state.

## Target design at a glance

| Part | Status |
|---|---|
| Schema modes `CreateOrCheck` (default), `CheckOnly`, `Migrate`, `RequireCurrent` | Available |
| Forward-only numbered C# migrations in streams, one per module plus the application's | Available |
| All pending migrations in one transaction, under a database lock, verified against the model before commit | Available |
| History table `<application prefix>spo_migrations`, written only by Frelis SPO | Available |
| Adoption of an existing database at a declared baseline | Available |
| Read-only migration status per source (`GetMigrationStatus`) | Available, experimental |
| Schema check once per model, database and mode; check at every open as an opt-in | Available |
| **A Frelis SPO-owned stream for system tables**, `frankenspo`: its migrations are built in, it comes in front of every other stream, and it exists only in a model that needs one of its tables. Version 1 creates the counter table of sequential numbers, `<application prefix>spo_sequence` | Available (the counter table) |
| More system tables in that stream: files and images, encryption keys, audit, security | Experimental |
| Indexes with an optional condition in the schema model, snapshots, migrations (`CreateIndex` and `CreateUniqueIndex` with a `SchemaIndexCondition`) and `CheckOnly`; the unique index of a one-to-one reference | Available |
| Declared indexes (`[SpoIndex]`): in the schema, in snapshots (a declared name is recorded), checked by `CheckOnly` | Available |
| Declared string length (`[SpoMaxLength]`): bounded columns in `CreateTable` and `AddColumn` (`SpoMigrationColumn.MaxLength`), the operation `ChangeMaxLength`, the length in snapshots and in `CheckOnly` | Available |
| Stable generated names for foreign keys (`fk_<table>_<columns>`) | Available; not recorded in the snapshot, which they follow from |
| Link tables named by association name in snapshots | Experimental |
| Migrations that switch tenant mode on or off; hidden tenant and company columns in keys and foreign keys | Experimental |
| Hierarchies: the type column with the root's id as the default of existing rows, parent-table columns and own tables in the derived class's stream, the `spo_types` table; complex value type member columns, named by owner and member field number so renames are column renames | Available, experimental |
| Views: `CreateView` / `DropView`, recreated by a definition hash, in dependency order | Experimental |
| Migrations run only by an explicit call; every data layer checked at startup; migrations per target for a database per tenant | Experimental |
| Legacy-mapped classes: audit columns added nullable | Experimental |
| Tables in other schemas: the `schema:` argument of the builder | Experimental (PostgreSQL) |
| `GenerateMigrationScript` exports pending migrations for administrators through the ObjectSpace factory | Available from source |
| Scaffolding a migration from the snapshot diff: the C# class, the provider's SQL script and the next snapshot (`SpoMigrationScaffolder`) | Available on SQLite, PostgreSQL and SQL Server |
| `MakeNullable`: a column starts to accept null (PostgreSQL and SQL Server; SQLite refuses it with `SPO1141`, a table rebuild is not built) | Available |
| `EnableTenantMode` / `DisableTenantMode`: migrations that switch tenant mode on and off | Available on SQLite, PostgreSQL and SQL Server |
| Company-owned tables created and dropped by migrations in the company shape, with the counter table's company column | Available on SQLite, PostgreSQL and SQL Server |
| Marking and unmarking a class that has rows, the counter table's company column on and off | Available on SQLite; PostgreSQL and SQL Server refuse it (`SPO1159`, temporary) |
| Diff against a live database instead of the committed snapshot; scaffolding classes from a database | Planned |
| SQL Server migrations; PostgreSQL creates a missing database in `CreateOrCheck` and `Migrate` | SQL Server in development; PostgreSQL available |
| Down-migrations; per-migration transactions; providers without transactional DDL | Not offered in 10.0 |

Under `CheckOnly` Frelis SPO never runs DDL: it checks, and the script API gives the SQL for the application's own
process. The rest of this page is the full design note for the parts that are built.

## Purpose

States how Frelis SPO upgrades an existing application database in place when the model changes, so that the code builds on one design. Today a schema is only created in an empty database (`CreateOrCheck`) or checked
(`CheckOnly`); any other difference is a `SpoSchemaMismatchException` and nothing changes. See also: [keys](keys.md), [providers](providers.md), [objectspace](objectspace.md).

A consumer installs the full schema of all its modules, several hundred entities, on every new install, and must upgrade customer
databases in place with every release. That is the yardstick for this design.

Goals, in order:

1. **Never lose or corrupt data silently.** A change that can lose data runs only when the migration says so explicitly; a change
   Frelis SPO cannot do safely is refused with a code, never approximated.
2. **All or nothing.** On a provider with transactional DDL (SQLite, PostgreSQL) an upgrade either commits completely, history
   included, or leaves the database exactly as it was.
3. **Reviewable.** Every migration is a C# file in the application's repository; the SQL it will run can be generated as a script
   before it runs.
4. **Same behaviour on every provider,** proven by the conformance suite; a provider-specific limit is declared and fails
   closed.
5. **Scales to hundreds of tables:** fresh installs do not replay years of history, and a normal start does not introspect every
   table.
6. **Additive to today's API:** `CreateOrCheck` and `CheckOnly` keep their meaning; applications that do not use migrations see no
   change.

## The design in one paragraph

A migration is a **forward-only, numbered C# class** with a list of provider-neutral operations. Frelis SPO **scaffolds** it from the
difference between a committed **model snapshot** and the current model; because entities and fields have stable IDs, a
renamed table or column is recognised exactly, never guessed. The developer may edit the file and add hand-written steps (data
updates, raw SQL). At start the application chooses a schema mode: `Migrate` applies pending migrations under a database lock, in
one transaction with the history rows, and verifies the result against the model before it commits; `RequireCurrent` only checks
the history and fails closed when anything is pending. A new, empty database is created from the current model and stamped with the
latest version of each stream instead of replaying every migration. There are no down-migrations.

## Migrations and streams

- A **stream** is an ordered sequence of migrations owned by one module or by the application. Its ID is a string set once
  and never changed (by default the module's name, e.g. `Frelis.SPO.Sales`; the application's own stream is `app`). Each stream
  owns the entities its assembly declares; an entity belongs to exactly one stream (activation error otherwise).
- A **version** is a positive 64-bit integer, unique within the stream and strictly increasing. Recommended form `yyyyMMddNN`
  (`2026110501`), but only the order matters. Numbers are never reused or renumbered (like field numbers).
- Streams are applied **in module registration order**, the application's stream last, each from its current version to its
  latest. A migration that needs another stream's table at a given version declares it (`[SpoMigration(…, After = "crm:2026110501")]`);
  a declared dependency that would be applied later is an activation error, so the order is checked, never assumed.
- Migrations are found **without reflection or assembly scanning:** the source generator lists the `[SpoMigration]` classes of an
  assembly in generated code, and the module or application registers that list (`builder.UseMigrations(...)`), as modules are
  registered today.

Shape as built (authoring only; `m.Update` and code steps are not built, raw `m.Sql` is):

```csharp
[SpoMigration("app", 2026110501, "AddInvoiceDueDate")]
public sealed class AddInvoiceDueDate : SpoMigration
{
    protected override void Up(SpoMigrationBuilder m)
    {
        m.AddColumn("invoice", new SpoMigrationColumn("due_date", SpoStorageType.DateTime, IsNullable: true));   // scaffolded
        m.CreateIndex("invoice", "ix_invoice_due_date", ["due_date"]);                                           // scaffolded
        m.Sql("SQLite", "UPDATE invoice SET due_date = issued_at");                                              // hand-written, one call per provider
        m.Sql("PostgreSQL", "UPDATE invoice SET due_date = issued_at");
    }
}
```

- Operations name **tables and columns as they were at that version**, without the application prefix: the prefix is a
  deployment setting and is added when the migration runs, so one migration serves every deployment. Entity prefixes, the naming
  convention and explicit names are already baked into the names, because the scaffolder writes the names the model
  produced at that time.
- Every name is validated with the identifier rules (SPO1003, the provider's length limit) when the migrations are registered,
  before anything runs.
- A migration never uses the ObjectSpace or the generated entity classes: they describe the current model, not the model at that
  version. Data steps work on tables and columns.
- Each migration has a **checksum**: SHA-256 of its canonical, provider-neutral operation list, raw SQL text included. The same
  migration has the same checksum on every provider.

## What a migration contains

| Source | What | Notes |
|---|---|---|
| **Scaffolded** from the model diff | Schema operations (next section) | Written into the C# file; the developer reviews and may edit it. |
| **Hand-written** | Extra schema operations, data steps, raw SQL | Added to the same `Up` or a migration of its own. |
| **Data steps** | `m.Update(table, set, where)` with parameter values or a column copy; `m.Execute(ctx => …)` code step with a parameterised command runner in the same transaction | No ObjectSpace, no tracking, no entity types. Values are always parameters. |
| **Raw SQL** | `m.Sql(provider, sql, parameters)` | A documented **trust boundary** (security.md): the text is a constant of application code, never built from input; values go in as parameters. A migration with raw SQL but no text for the running provider fails closed (code) before the upgrade starts. Raw SQL is never generated by the scaffolder. |

**Fresh installs skip data steps.** A new database is created from the current model (below); there are no rows to transform.
Reference or seed data is the application's install step, not a migration.

## Model snapshot and diff

- Each stream has a **snapshot file** committed next to its migrations (canonical JSON, one file per stream so a module's diff stays
  small): per entity its ID (GUID), table name, key, and per field its number, column name, storage type and format, nullability, precision/scale, max length; foreign keys and `UNIQUE`; the plain index of each reference column (written
  only when an entity has one, so a model without references keeps its hash); declared indexes (planned). Base columns
  appear under their reserved field numbers, so renaming or switching them off is an ordinary change.
- The **scaffolder** (`SpoMigrationScaffolder` in `Frelis.SPO.Core.Migrations`; it opens no connection and runs nothing) compares the
  snapshot with the compiled model by **entity ID and field number**, never by name:

| Change in the model | Generated operation | Additive? |
|---|---|---|
| New entity | `CreateTable` with key, foreign keys (no `ON DELETE`), `UNIQUE` for one-to-one | yes |
| New field, nullable | `AddColumn` nullable | yes |
| New field, not nullable | `AddColumn` with a default the developer must fill in (the scaffold does not compile until it is set) | yes |
| Table or column name changed, same ID | `RenameTable` / `RenameColumn` | no (old code breaks) |
| New declared index / unique index | `CreateIndex` / `CreateUniqueIndex` | yes / no (can fail on duplicates) |
| Index removed or its columns changed | `DropIndex` (+ `CreateIndex`) | no |
| Field or entity removed | `DropColumn` / `DropTable`, marked **data loss** | no |
| Precision widened | PostgreSQL `numeric(p,s)` type change; SQLite `ScaledInteger` scale up = `UPDATE … SET c = c * 10^Δ` | no |
| Max length widened or removed | `ChangeMaxLength`: PostgreSQL `varchar(n)` change; SQLite nothing (checked when saved) | no |
| Field starts to accept null | `MakeNullable` (PostgreSQL, SQL Server); refused on SQLite (`SPO1141`) | no |
| Tenant mode turned on or off | `EnableTenantMode` last, after every other change in the plain shape, with a `#error` until the developer names the tenant of the existing rows; `DisableTenantMode` first, marked **data loss**. Between two snapshots in tenant mode, created tables, keys, foreign keys and indexes are written with the tenant column. A new reference column in tenant mode is added with its composite foreign key (`AddColumn(table, column, SpoMigrationForeignKey)`); SQLite refuses it at scaffold time, as it cannot add a foreign key of more than one column to a table | no |
| Company-owned class created | `CreateTable` in the company shape: the hidden company column behind the tenant column, the primary key without it, `uniqueKeys: [[tenant,] company, key]` as the target of references, foreign keys between company-owned tables led by ([tenant,] company), and indexes led by ([tenant,] company) except the plain index of a reference to a shared class | yes |
| A class marked or unmarked `[SpoCompanyOwned]` while it has a table; company mode turned on or off once the snapshot has a sequential number | `MarkCompanyOwned` last (after `EnableCompanyMode`), with a `#error` until the developer names the company of the existing rows; `UnmarkCompanyOwned` first (before `DisableCompanyMode`), marked **data loss**. Both list the classes' tables, the link tables that were there and the entity ids of the classes' counters; every other change is written in the shape before marking and after unmarking. SQLite only for now: PostgreSQL and SQL Server refuse them (`SPO1159`, temporary) | no |
| View added, changed (definition hash), removed, or depending on an altered table | `DropView` in reverse dependency order before table operations; `CreateView` in dependency order after table operations (no data loss) | no |
| Anything else | **Refused** with the list of changes; the developer writes the migration by hand (add + copy) | — |

- **Refused in the first version** (the scaffolder reports them; a hand-written migration may do them with add + copy + drop): change
  of storage type or storage format (e.g. decimal `Text` → `ScaledInteger`, `Guid` blob → text), nullable → not nullable, change of
  the primary key, narrowing precision, scale or max length, adding a foreign key to an existing column on SQLite.
- **Data loss is opt-in:** a migration containing `DropColumn`, `DropTable` or a narrowing hand-written step runs only with
  `[SpoMigration(…, AllowDataLoss = true)]`; otherwise registration fails with a code. The scaffolder writes the flag commented out.
- **Additive** migrations (only `CreateTable`, nullable or defaulted `AddColumn`, non-unique `CreateIndex`) are recorded as such in
  the history; this lets an older application version keep running against a newer database (startup, below).
- Declared indexes (`[SpoIndex]`, built) and max length (built) enter the snapshot and diff when they are introduced; the
  snapshot format has room for them from the start, so adding them is not a format break.

**As built:** `SpoMigrationScaffolder.Scaffold(definition, provider, previousSnapshot, options)` returns a
`SpoMigrationScaffoldResult` with `Changes`, `Refused`, `MigrationCode`, `Script` and `Snapshot`. The previous snapshot is the committed text of
`SpoModel.ExportSchemaSnapshot()` or of an earlier `SpoMigrationScaffoldResult.Snapshot`; null means a database without tables. It is outside
input: it is read strictly and every name in it must be a valid identifier, or the scaffold fails with `SPO1143`. Operations run in a
fixed order: indexes that go (under the old table names), tables that go (a referring table first), renames, dropped columns, changed
columns, added columns, new tables, then new or rebuilt indexes; an index on a column whose type changes is rebuilt. A new field that is
not nullable gets the default `FILL_IN_DEFAULT_VALUE`, which does not compile in C# and which no database accepts in the script
(`DEFAULT (FILL_IN_DEFAULT_VALUE)`). Precision widening is refused in this version, like the other rows of the refused list, and so are a
removed reference field, a change to a key column's length or nullability, any change to `[SpoSequential]`, a removed or changed text-enum
member, and a change to the columns of a link table. The provider decides last: an operation it cannot run (SQLite `MakeNullable`) is
refused at scaffold time. `WriteFiles(directory)` writes `<class>.cs`, `<class>.sql` and `<class>.snapshot.json`, all three or none: it
fails with `SPO1142` when anything was refused, and never overwrites a file. The script is the executor's statements through the same
renderer, in one transaction, with a header, the executor's checks against the live database as comments, and no history row;
`Migrate` applies and records the C# migration.

## Operations per provider

All DDL is rendered by the provider's dialect; Core and the migration runner hold only provider-neutral operations.

| Operation | SQLite | PostgreSQL |
|---|---|---|
| `CreateTable` | `CREATE TABLE` with inline `CONSTRAINT fk_<table>_<columns> FOREIGN KEY` (forward references allowed, so table order only matters for readability) | `CREATE TABLE`; foreign keys of a cycle added with `ALTER TABLE … ADD CONSTRAINT` after all tables |
| `AddColumn` nullable | `ALTER TABLE … ADD COLUMN` | same |
| `AddColumn` not null + default | `ADD COLUMN … NOT NULL DEFAULT <literal>` (SQLite requires a constant, non-null default) | same; metadata-only on current PostgreSQL |
| `AddColumn` with foreign key (`AddColumn(table, column, referencedTable, referencedColumn)`, the column of a reference) | `ADD COLUMN … CONSTRAINT fk_… REFERENCES`, allowed only nullable and without a default (SQLite rule); otherwise refused (`SPO1051`) | `ADD COLUMN … CONSTRAINT fk_… REFERENCES … DEFERRABLE INITIALLY IMMEDIATE`; on SQL Server a named `FOREIGN KEY` constraint in the same statement, and a text column gets the bounded length of a key column |
| `CreateIndex` / `CreateUniqueIndex` | `CREATE [UNIQUE] INDEX` | same, inside the transaction (blocks writes to that table while it builds; `CONCURRENTLY` cannot run in a transaction and is later work). A unique index over rows that hold the same values twice fails with `SPO1126`, which names the index |
| `DropIndex` | `DROP INDEX` | same |
| `ChangeMaxLength` | no statement: text has no length. A shorter length runs one check that fails when a stored text is longer | `ALTER TABLE … ALTER COLUMN … TYPE varchar(n)` (or `text`), with `COLLATE "C"`; PostgreSQL refuses a shorter type itself when a stored text is longer. SQL Server: a check for a longer stored text, then `ALTER COLUMN … nvarchar(n)` with collation and nullability; an index on the column is dropped before and created after |
| `ResetSequence(entityId, fieldNumber)` | `DELETE` of the counters of one sequential property from the counter table, run only when that table exists. For the migration that changes `SeriesBy` (behind `DropIndex` and `CreateUniqueIndex`) or removes `[SpoSequential]` (behind `DropIndex`): the series start again behind the highest stored number. No stored number changes | the same `DELETE`, guarded by `to_regclass` on PostgreSQL and `OBJECT_ID` on SQL Server |
| `MakeNullable` | refused with `SPO1141`: SQLite drops `NOT NULL` only by rebuilding the table, which is not built | `ALTER TABLE … ALTER COLUMN … DROP NOT NULL`; SQL Server: `ALTER COLUMN` with the type, collation and `NULL` |
| `EnableTenantMode(existingRows, column, tables)` / `DisableTenantMode(column, tables)` | Each listed table, and Frelis SPO's counter table when it exists in the shape before the switch, is rebuilt from what the catalog reports: create under a temporary name, copy, drop, rename, indexes. The key, every foreign key (found by shape, re-created with the convention name) and every index get the tenant column in front, or lose it; an index named by the convention takes the convention's new name, any other keeps its name; a condition is this database's own text. Before any DDL: a series key longer than 432 characters is refused (`SPO1150`), and turning the mode off with more than one tenant in a table (`SPO1151`). An expression index, a check, a generated column, an `ON DELETE` action or a foreign key to a table outside the switch is refused (`SPO1152`). Foreign-key enforcement is off for the whole upgrade transaction (it can be set only before `BEGIN`), and `foreign_key_check` decides before the commit. A model in tenant mode creates the counter table in the tenant shape | `ALTER TABLE` in place: the same shape from the catalog (on PostgreSQL the condition from `pg_get_expr`, on SQL Server `filter_definition`), the same checks before any DDL; then the foreign keys are dropped, then indexes, unique constraints and the primary key, the tenant column is added with the given tenant and its default removed (or dropped), and keys, indexes and last the foreign keys are created again, which checks every row. A switched table has the tenant column **last**, where a created one has it first; `CheckOnly` does not compare the order of columns. SQL Server: an undeclared key text shrinks from `nvarchar(450)` to `nvarchar(442)` after the check that no stored text is longer (`SPO1150`), and grows back when the mode is turned off, except a column the target model declares as 442; the counter table's series key goes from 440 to 432 characters and back (on PostgreSQL too). Refused (`SPO1152`, named by table and part): an expression or `INCLUDE` index, another index method, operator class, collation or sort order, an exclusion or deferrable key, a foreign key with an action, `MATCH FULL` or to a table outside the switch |
| `RenameTable` / `RenameColumn` | `ALTER TABLE … RENAME [COLUMN]` | same |
| `DropColumn` | `ALTER TABLE … DROP COLUMN` (refused by SQLite on key, indexed, unique or foreign-key columns: the migration drops the index first or the operation is refused) | same |
| `DropTable` | `DROP TABLE` | same |
| `CreateView` / `DropView` | `CREATE VIEW <name> AS <select>` / `DROP VIEW IF EXISTS <name>` | same (SQL Server: `CREATE VIEW [schema].[name] AS <select>` / `DROP VIEW IF EXISTS [schema].[name]`) |
| Precision change | `ScaledInteger`: `UPDATE` to rescale; `Text`: nothing | `ALTER COLUMN … TYPE numeric(p,s)` |
| Table rebuild (create new, copy, drop, rename) | **not in the first version** | not needed |

- **Defaults are literals.** Neither provider accepts parameters in DDL, so a default is a typed value rendered by the dialect in the
  column's stored format: numbers and booleans by an invariant formatter, text with quotes doubled and NUL
  rejected, `Guid` and `byte[]` as hex blob or text per format. Never a string spliced in from outside. This renderer is new attack
  surface and gets the injection cases of security.md.
- **As built for SQLite:** the executor is internal (`SqliteMigrationExecutor.Apply`, inside the caller's transaction; the runner calls it). Table names get the application prefix; index names are used as written. Raw `Sql` runs only for the provider named `SQLite`, with parameters bound as `$name`; values of type null, bool, int, long, double, string and byte[] are accepted, anything else is refused (SPO1052). `DropColumn` on a key, indexed, unique or foreign-key column is refused (SPO1051).
- **SQLite version:** the operations above need SQLite 3.35 or later (`DROP COLUMN`; `RENAME COLUMN` needs 3.25). The bundled SQLite
  of `Microsoft.Data.Sqlite` meets it; the runner checks `sqlite_version()` before it starts and fails closed with a code otherwise.
- **SQLite and foreign keys:** DDL runs with `foreign_keys` on; the runner sets `PRAGMA defer_foreign_keys = ON` inside the
  transaction and runs `PRAGMA foreign_key_check` before commit, so a data step that leaves an orphan fails the upgrade.
- **PostgreSQL** runs the upgrade with `SET LOCAL lock_timeout` (configurable), so it fails with a code instead of queueing behind a
  long-running transaction while holding locks.
- **Providers without transactional DDL** (a provider capability, e.g. a future MySQL provider): each operation commits on its own. The
  runner writes the history row with state `started` before the first operation and `applied` after the last; a `started` row at the
  next start fails closed with a code ("interrupted migration") until an operator repairs the database and marks it. The first
  version supports only providers with transactional DDL; the capability is declared now so such a provider fails closed at
  activation when `Migrate` is used.

## History table

One table per database and application prefix, created and written **only by Frelis SPO**: `<application prefix>spo_migrations`
(the naming convention does not apply; the name is fixed so tools can find it).

| Column | Type (neutral) | Meaning |
|---|---|---|
| `stream` | text, key part 1 | Stream ID. |
| `version` | 64-bit integer, key part 2 | Migration version; for an install row the stream's latest version. |
| `name` | text | Migration name (`AddInvoiceDueDate`), `install`, or the baseline's name. |
| `kind` | text | `migration`, `install` (fresh database created from the model), `adopted` (existing database taken over at a baseline). |
| `adopted_from` | text, nullable | For `adopted` rows: adoption source and foreign version (`interim:42`); otherwise NULL. |
| `checksum` | text | SHA-256 of the migration's operations; for an `adopted` row, of the baseline snapshot; empty for `install`. |
| `model_hash` | text | Hash of the stream's snapshot after this row; the fast startup check compares it. |
| `additive` | boolean | The migration only adds (see diff). |
| `state` | text | `applied`; `unrecorded` on the `install` rows of a new database until its update scripts are recorded as skipped; `started` only on providers without transactional DDL. |
| `applied_at` | text, UTC `yyyy-MM-ddTHH:mm:ss.ffffffZ` | From the model's `TimeProvider`, same text on every provider (the `TextUtc` form). |
| `spo_version` | text | Frelis SPO version that applied it. |
| `duration_ms` | 64-bit integer | Time the migration took. |

- Each row is inserted **in the same transaction as its migration**, so the history can never claim a migration that did not commit,
  and a migration can never commit without its row.
- The history table is not part of any stream's model and is ignored by `CheckOnly` and the extra-table rules.

## Schema modes and startup

`SpoSchemaMode` gains two values; the existing two do not change and never read or write the history.

| Mode | Empty database | History present | Tables but no history |
|---|---|---|---|
| `CreateOrCheck` (today) | Create from model | Exact check, as today | Exact check, as today |
| `CheckOnly` (today) | Check fails (missing tables) | Structure check, no DDL, as today | Structure check, as today |
| **`Migrate`** | Create from model, write one `install` row per stream, one transaction | Apply pending migrations, verify, commit (below) | Adopt if an adoption is declared and matches (see [Baseline and adoption](#baseline-and-adoption)); otherwise fail closed with a code: "not under migrations" |
| **`RequireCurrent`** | Fail closed: pending | Nothing pending and `model_hash` matches → open; otherwise fail closed with a code | Fail closed with a code |

- **Codes, never SQL:** every failure carries a runtime code and names streams, versions and migration names, never SQL text or values
. Distinct codes for: migrations pending, database newer than the application, interrupted migration, checksum
  mismatch, not under migrations, adoption mismatch, unknown foreign version, migration failed, lock timeout, unsupported provider or
  SQLite version.
- **Database newer than the application** (rolling deploys, an old instance still running): if every unknown history row of a stream
  is `additive`, the older application opens normally (the extra tables and columns follow the `CheckOnly` tolerance); otherwise it
  fails closed. **Downgrade is refused:** there are no down-migrations; recovery is a backup or a new forward migration.
- **Checksum mismatch** (an applied migration was edited): fail closed in both modes. An explicit, logged repair call that rewrites the
  stored checksum comes with the runner.
- **Fast start for large models:** `RequireCurrent` and an up-to-date `Migrate` read the history rows only and compare `model_hash`;
  they do not introspect hundreds of tables on every start. The full structure check runs after every applied upgrade (verify step)
  and on demand (`VerifyAsync`).
- **Once per database:** a model reads the history at the first open of a database and not at later opens, so an instance that
  is already running does not notice a migration applied by another instance; restart it, or build the model with
  `CheckSchemaOnEveryOpen()` to read the history at every open.
- **Adopting an existing database** (today's `CreateOrCheck`/`CheckOnly` users, or a database an application's own SQL migrator
  created): see [Baseline and adoption](#baseline-and-adoption).

Recommended use, documented with the build: **single-user apps** (mobile, desktop, a SQLite file per user) use `Migrate` at start;
**servers with several instances** apply migrations in a separate deployment step (a small console command calling
`ApplyMigrationsAsync`, or the reviewed script) and run the instances with `RequireCurrent`.

### Applying an upgrade

**As built:** `SpoSchemaMode.Migrate`, `SpoModel.ApplyMigrations(Async)` and `RepairMigrationChecksum`. Until entities belong to streams, every stream that has migrations is stamped with the hash of the whole model, and the verify step is the `CheckOnly` structure check of every model table. An empty database is created and stamped (an `install` row per stream at its latest version; migrations are not replayed). A database that is newer, or has an edited applied migration, fails closed (SPO1043, SPO1055); the "additive newer database" tolerance is later work. The commit is retried by reading the history back on the same connection, not by reconnecting; if that fails the outcome is SPO1058. The failing migration is named (SPO1056) but not the operation index. The lock wait is the executors' default of 5 seconds. Foreign keys created by migrations on PostgreSQL are `DEFERRABLE INITIALLY IMMEDIATE` and model-created ones are not; both enforce the same rule and the structure check does not look at foreign keys, so the difference is harmless.

1. Open a dedicated connection (with the connection hook) and begin a transaction.
2. **Take the lock:** PostgreSQL `pg_advisory_xact_lock(<key derived from the history table name and the current schema>)`, released at commit or rollback;
   SQLite `BEGIN IMMEDIATE`, which holds the database write lock for the whole upgrade (other writers wait for the busy timeout).
   A lock not acquired within the configured timeout fails with a code and changes nothing.
3. **Read the history again under the lock.** If another process finished the upgrade meanwhile, nothing is pending: commit and open.
4. Check checksums, data-loss flags, provider support and dependencies of everything pending before running the first statement.
5. Apply all pending migrations of all streams **in one transaction**, each followed by its history row.
6. **Verify:** run the `CheckOnly` structure check of the current model, and on SQLite `PRAGMA foreign_key_check`. A difference rolls
   the whole upgrade back with a code: a migration that does not produce the model never commits. After it, a stream that carries the
   model hash (the application's) and got no migration of its own takes the new hash on its latest history row, so an upgrade by
   module streams alone leaves the database current. Without an applied migration nothing is restamped.
7. Commit.

**Failure.** Any error rolls back the whole upgrade; the database stays at its previous version, and the exception names the migration
and the operation index, with the provider exception as `InnerException` (typed where it is a constraint, e.g. a unique
index over duplicate rows). **Uncertain commit** (the connection fails during `COMMIT`): because history rows commit with their
migrations, the outcome can be decided by reading the history; the runner reconnects once and reports success or a clean failure. Only
when the database cannot be reached it throws an uncertain-outcome exception (new code) listing the migrations, and the next start
decides from the history.

## Baseline and adoption

An application may already have databases in the field before it uses Frelis SPO migrations: created by `CreateOrCheck`, owned by
`CheckOnly`, or created and upgraded by the application's own interim SQL migrator with **its own version table**. Frelis SPO must take
such a database over at a known point and continue with its own migrations from there, without touching the data.

**Declaring a baseline.** A stream declares one baseline migration, `[SpoBaseline("app", 2026120101, "AdoptFromInterim")]`. It is
scaffolded like any migration, but instead of operations it carries the **full schema snapshot of the stream at that version** (the
schema the interim migrator produces at its last version). Migrations after it are ordinary migrations. On a fresh install the
baseline changes nothing (the database is created from the current model, as always).

**Recognising the foreign version.** The baseline names how the existing database proves it is at the adoption point:

- *Without a foreign version table* (databases of `CreateOrCheck`/`CheckOnly` users): the structure check alone decides.
- *With a foreign version table* (an interim migrator): the application registers an **adoption source**: the foreign version table's
  name (validated like any identifier) and a reader that returns the database's foreign version as text, plus the list of foreign
  versions that equal the baseline (`"42"` → `app:2026120101`). The reader is application code, called in Frelis SPO's transaction
  with a parameterised command runner: a documented trust boundary like raw SQL (security.md). When the foreign table's format is
  known, a declarative reader (table, version column, how to pick the latest row) can replace the callback for that format; the API
  takes either.
- A foreign version that is not in the list (older: the interim migrator must finish first; newer: unknown changes) fails closed with
  a code naming the foreign version, never a guess.

**Verifying.** Under the migration lock (step 2 of [applying an upgrade](#applying-an-upgrade)), Frelis SPO reads the foreign version,
then runs the **`CheckOnly` structure check against the baseline's snapshot** (not the current model): every table and column of the
snapshot must exist with the expected type, nullability and key; extra tables (the foreign version table among them), extra nullable
or defaulted columns, triggers and indexes the model does not declare are tolerated, exactly as `CheckOnly` does today.

**On mismatch** nothing is written: no history table, no row, no DDL. The exception has its own code and reports the first difference
with the existing `SpoSchemaMismatchKind` (missing table or column, column differs, key differs) and the table and column names, never
values. The application fixes the database (or its interim migrator) and starts again.

**On success**, in the same transaction: the history table is created, one row of kind `adopted` is written for the stream with the
baseline version, and its new `adopted_from` column records the source and foreign version as text (`interim:42`); then any
migrations after the baseline are applied and the result is verified against the current model before the single commit. Adoption
and the following upgrade are therefore one all-or-nothing step, and a second process waiting on the lock finds the history and
does nothing.

**The foreign version table is left alone.** Frelis SPO never writes, renames or drops it; it is an extra table to `CheckOnly`. Once
every database is adopted, the application may remove it with a hand-written migration (`DropTable` with `AllowDataLoss = true`). A
database that has both a Frelis SPO history and a foreign version table is treated by the history only.

`Migrate` adopts automatically when a baseline is declared and the database has tables but no history, so unattended customer
upgrades need no extra step; `AdoptAsync(stream)` does the same explicitly (deployment step, then `RequireCurrent`), and
a planned `GenerateScript` would emit the adoption (check queries are not scriptable, so the script starts with a comment naming the foreign
version it assumes and the history row it writes).

**As built:** a baseline is registered with `SpoModelBuilder.UseBaseline(new SpoBaselineRegistration(stream, version, name, snapshotJson, source))`; the `[SpoBaseline]` attribute with generator emission and the scaffolded snapshot file are not built yet. Get the snapshot text with `SpoModel.ExportSchemaSnapshot()`: export it once, at the version you baseline, then commit it as a file or constant. `SpoAdoptionSource(name, foreignTable, readVersion, baselineVersions)`; the reader gets an `ISpoAdoptionReader.ReadText(sql)` that only reads. A missing foreign table or an unreadable or unknown version is SPO1060; a structure difference is SPO1059; both write nothing. The `adopted` row's `checksum` is the hash of the baseline snapshot and its `model_hash` is the stream's current model hash; `adopted_from` is `name:foreignVersion`, or `structure`. **Tenant and company mode:** `ExportSchemaSnapshot()` writes `tenantMode` and `companyMode` when on (a model without them exports what it did before), and a baseline whose snapshot carries them is checked in that shape: the tenant column first, the company column of a company-owned table, and the primary key ([tenant,] key). The application's baseline works in company mode; a module's baseline still does not (`SPO1159`). Adoption also adopts Frelis SPO's own streams (counter table, type table, request log) whose tables already exist: each is checked against the model's shape and stamped `adopted` at its latest version; a different shape is `SPO1059`, a missing table is created by its stream. `SpoModel.ApplyMigrations` adopts too; `Adopt` is the same work but requires a declared baseline. An adopted database is not checked against a baseline of a stream it has no baseline for. Streams without a baseline in an adopted database get their migrations applied from the start.

## Fresh installs and large models

- A new database is **created from the current model** in one transaction (tables, keys, foreign keys, unique constraints, indexes)
  and stamped with an `install` row per stream. Several hundred `CREATE TABLE` statements in one transaction are ordinary for both
  providers. Years of migrations are never replayed on install.
- This is only safe if replaying the migrations gives the same schema as creating from the model. The conformance suite gets a helper
  every application can use in its own tests: **replay all migrations on an empty database, then verify against the model**, on every
  provider the application targets. A consumer runs it in CI for each release.
- **Oldest supported version:** a stream may declare a squash point: migrations below version N are removed and a database older than
  N fails closed with a code naming the release that must be installed first. Implemented by `SpoModelBuilder.UseSquashPoint`:
  code SPO1066, checked before anything is written by `Migrate`, `RequireCurrent`, adoption and `GetMigrationStatus`; the replay helper
  refuses a squashed stream, because its earlier migrations are no longer in the model. A consumer that supports customers skipping releases
  keeps migrations back to its oldest supported release.
- **One snapshot file per stream** keeps review diffs small; the scaffolder and diff are linear in the number of entities.

## Generated scripts

Applications that have operators review or apply schema changes can call
`GenerateMigrationScript` or `GenerateMigrationScriptAsync` on their ObjectSpace factory.
The factory reads the selected layer's catalog and history, then generates the pending schema SQL with
a comment for each migration and the resulting history stamps. A fresh database receives the current schema
and install stamps. The script runs on the inspected database or a copy with the same starting state.

Pending update scripts and seeders may implement `ISpoScriptableStep` to supply SQL for the target provider.
The factory reports all pending steps that lack SQL in `SpoMigrationScriptException` (`SPO1646`).
After an operator runs the script, the application's `RequireCurrent` startup mode checks the recorded state.

## Compared with other tools

- **EF Core migrations** keep a C# model snapshot in the project, scaffold a migration class with `Up` and `Down` from the snapshot
  diff, and record applied migrations in a history table (migration ID and product version). Renames are guessed from names and often
  scaffolded as drop + add, which the developer must notice. `Migrate()` applies at start; idempotent scripts and executable bundles
  serve review and deployment; recent versions take a database lock while migrating. On SQLite, operations SQLite cannot do are
  emulated by rebuilding the table. Frelis SPO keeps the snapshot-and-scaffold idea but detects renames exactly by stable ID, has no
  `Down`, and refuses instead of rebuilding in the first version.
- **FluentMigrator** has hand-written C# migrations with a numeric version attribute, `Up` and optional `Down`, a version table, many
  database dialects and profiles; there is no model, so no diff. Frelis SPO's operation list is close to its builder style, generated
  from the model instead of written by hand.
- **DbUp** runs embedded SQL scripts in name order once each, journals them in a table, and is forward-only with no model and no
  down-scripts. Frelis SPO shares the forward-only rule and the journal, and offers raw SQL only as a step inside a typed migration.
- **Automatic schema update at connect** compares persistent classes with the database at connect and creates missing tables and columns,
  never dropping or changing existing ones and keeping no version history; application frameworks built on such ORMs add module updater
  classes keyed by module version for data and other changes. Frelis SPO does not change a schema without a migration: automatic
  additive updates hide DDL in a normal start and race between instances. Its per-module updaters correspond to streams here.

## Not in scope

Down-migrations; automatic schema changes without a migration; reverse engineering a model from a database; migrating between
providers; schemas other than the provider's default; stored procedures; online or zero-downtime schema changes beyond the additive rule; editing data through the
ObjectSpace inside a migration.
