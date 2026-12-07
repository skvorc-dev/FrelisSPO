# Providers

**Status: tested** for SQLite and PostgreSQL through one shared conformance suite. The SQL Server provider is being
built (step F12a): it creates and checks the schema, applies migrations, and reads and writes objects; the first half
of the shared suite runs on it, the rest follows, and it is not released. The provider factories with configuration keys, the frozen public provider contract and the published conformance
suite are planned.

What a database provider must offer, how its capabilities are declared and checked, and how the three in-repository
providers differ. Sources: D-34, D-39, D-57, D-59, D-60, D-61, D-62, D-85, D-95, D-107, D-117, D-122, D-126, D-144,
step files P1-F9, P1-F12,
P1-F24. User guides: [site/postgresql.md](../../site/postgresql.md).

## Division of work — Available (D-34, D-60)

```mermaid
flowchart LR
    core["Core: metadata, query model, schema model, commit pipeline"] --> seam["Dialect seam: quoting, parameter markers, paging,<br/>null-safe equality, string matching, DDL, name folding"]
    core --> rw["Typed row reader and writer contract"]
    seam --> p["Provider"]
    rw --> p
    p --> drv["Database driver"]
```

- Provider interfaces live in `Frelis.SPO.Abstractions`; `Core` references no provider.
- `Core` turns metadata into a provider-neutral schema model and a provider-neutral query model and validates them. A
  provider only renders SQL in its dialect, binds parameters, reads rows and maps errors.
- Keys travel as a provider-neutral ordered key value ([keys](keys.md)).
- A new provider is purely additive: it must not change the SQL of another provider (their golden SQL files stay
  identical).

## Contract — Available

1. **Capabilities are code** (D-39): a `SpoCapability` set declared by each provider and checked against what the
   model needs when the model is activated. A missing mandatory capability is `SpoCapabilityMissingException`; it
   never degrades to a no-op. The feature manifest is the statement for people; it is not read at run time.
2. **Declared limits** (D-60): identifier length and parameters per command are declared by the provider and checked
   at activation.
3. **Values are parameters; identifiers come from validated metadata** ([query and security contract](query-security.md)).
4. **Portable semantics** (D-61): empty string distinct from NULL, NULL ordering as in LINQ to Objects, ordinal and
   case-sensitive string comparison whatever the database collation, exact decimals where the database has them.
5. **Typed errors** (D-62): constraint violations map to provider-neutral exceptions with names and never values. The
   provider exception stays as `InnerException`.
6. **Uncertain commit** is reported as such (D-29).
7. **Typed rows** (D-107): providers implement `ISpoRowReader` and `ISpoRowWriter` and bind each table to a
   slot-to-column map at activation. The contract is public for generated code, hidden from IntelliSense and
   experimental.
8. **Schema**: transactional DDL or a declared capability without it; `CreateOrCheck`, `CheckOnly` and the migration
   operations ([migrations](migrations.md)); the schema check once per database (D-122) with an optional check at
   every open (D-117).
9. **Tests run against the real database**, never a mock, through the shared conformance suite plus the provider's own
   golden SQL files (D-105 (4)).

## The three providers

| | SQLite | PostgreSQL | SQL Server |
|---|---|---|---|
| Status | Available | Available | In development, not released (step F12; see [SQL Server](../../site/sql-server.md)) |
| Package | `Frelis.SPO.Provider.SQLite` | `Frelis.SPO.Provider.PostgreSQL` | `Frelis.SPO.Provider.SqlServer` |
| Driver | `Microsoft.Data.Sqlite` | Npgsql | `Microsoft.Data.SqlClient` |
| Versions | 3.35 or newer for migrations | — | SQL Server 2022 and newer, Azure SQL Database, Azure SQL Managed Instance |
| Isolation | serializable | read committed | snapshot isolation required; activation refuses a database without it |
| Row locks | none; a block holds the database write lock | `FOR SHARE`, `FOR NO KEY UPDATE`, `NOWAIT`; `lock_timeout` | `WITH (REPEATABLEREAD, ROWLOCK)`, `WITH (UPDLOCK, ROWLOCK)`, `NOWAIT`; `LOCK_TIMEOUT` |
| Savepoints | `SAVEPOINT`, `RELEASE`, `ROLLBACK TO` | the same | `SAVE TRANSACTION`, `ROLLBACK TRANSACTION <name>`; no release |
| `Guid` | 16-byte BLOB, big-endian (or text) | `uuid` | `uniqueidentifier` with a fixed byte permutation, so version-7 values insert in time order |
| `decimal` | text, or a scaled integer with `[SpoPrecision]` | `numeric` | `decimal(p, s)`; `[SpoPrecision]` required, at most 28 |
| Text | ordinal by construction | deterministic collation | `nvarchar` with a binary collation; trailing spaces fail closed; text in a key, a unique key or a reference is `nvarchar(450)` until `[SpoMaxLength]` exists (step F8) |
| Stored procedures | none (a model that declares one fails at activation) | later (D-120) | later |
| Creates a missing database | file is created | Planned (card P1.F12.17) | In `CreateOrCheck` and `Migrate`, with a connection string |

Where a database behaves differently, the provider closes the difference or fails closed with a typed error. Nothing
differs silently.

Storage formats (`UseStorageFormats`) apply only where the provider has no native type for the value (D-153): they choose
the stored form on SQLite; on PostgreSQL and SQL Server a `Guid` stays `uuid` / `uniqueidentifier` and a `DateTime` or
`DateTimeOffset` stays the native timestamp type, whatever the format says. One model configuration therefore works on
every provider: a model with text formats checks clean against a PostgreSQL or SQL Server database created without them.
Enum formats apply everywhere, since no provider has a native enum type. A schema difference always names its column; a
key difference names the key's columns.

## Connections

- **A connection string** per provider — Available.
- **An application-owned connection source** (for example the application's own data source object), keeping its
  pooling and settings (D-59) — Available on PostgreSQL.
- **The connection-opened hook** (D-57): application code runs on every connection Frelis SPO opens, before any of its
  SQL. A documented trust boundary — Available on SQLite.
- **An ObjectSpace on the application's connection and transaction** — Available, experimental
  ([ObjectSpace](objectspace.md)).
- **Provider factories and keys — Available, experimental (step F9, D-85).** Each provider package has an
  `ISpoProviderFactory` with a `Key` (`sqlite`, `postgresql`, `sqlserver`) and `Create(SpoProviderSettings)`. The settings
  are the connection string (`SpoProviderSettings.ConnectionStringKey`) and the provider's own keys, which ignore case. A factory
  refuses a key it does not know, a missing connection string or a value it cannot use (`SPO1135`), naming the key and never
  the value. A source generator in each application that references a provider package and Core emits a module initializer
  that calls `SpoProviderRegistry.Register`, so `SpoDataLayerOptions.UseProvider(key, settings)` and the `Database` key in
  configuration find the provider. An unknown key is `SPO1133`, which lists the registered keys; a second factory type under
  the same key is `SPO1134`. `UseProvider(factory, settings)` needs no registration. What a provider built from settings
  owns (the PostgreSQL data source) is disposed with the factory; what the application passed in never is (D-59). No connection string ever appears in a message,
  log line or trace event. User guide: [Configuration](../../site/configuration.md).

## Execution and connection security — Available (SQLite, PostgreSQL)

What the two built providers do today, and what stays the application's choice. Sync and async forms follow D-81.

**SQLite (`Microsoft.Data.Sqlite`)**
- Its async methods complete synchronously: the driver has no real async I/O. `…Async` calls are safe to use but do
  not free a thread while the database works.
- Every connection Frelis SPO opens gets `foreign_keys=ON` and a 5-second busy timeout; file databases also get the
  WAL journal (D-34). A connection the application passes in keeps its journal mode and timeout.
- One writer at a time. With WAL, readers do not block the writer, but a long-running read delays checkpoints, so the
  WAL file grows until the read ends. A second writer waits for the busy timeout and then fails.
- Isolation is serializable (D-61).

**PostgreSQL (Npgsql)**
- Async calls are real async I/O.
- Isolation is read committed (D-61); the optimistic version check is the guarantee against lost updates (D-31).
- Frelis SPO does not choose TLS settings: they come from the application's connection string or `NpgsqlDataSource`
  (D-57, D-59). Use `SSL Mode=VerifyFull` with a trusted root certificate in production. `Prefer` and `Require`
  encrypt but do not verify the server, so they do not stop a man-in-the-middle.

**Both**
- Values are always parameters; identifiers come from validated metadata ([query-security](query-security.md)).
- Credentials never belong in code, samples or logs; tests use `:memory:`, temp files or throwaway containers.
- The connection-opened hook (D-57) runs application code on every connection: a documented trust boundary, like
  raw SQL.

**Date and time contract**

| Type | SQLite (default) | PostgreSQL | Rule |
|---|---|---|---|
| `DateTime` | INTEGER UTC ticks (D-44), or `TextUtc` (D-52) | `timestamptz` | must be UTC when saved; a non-UTC value is rejected, never converted; PostgreSQL keeps microseconds and rejects finer ticks instead of rounding |
| `DateTimeOffset` | TEXT round-trip (offset kept, not queryable) or `TextUtc` (D-50) | `timestamptz` | `TextUtc` and PostgreSQL reject a non-zero offset and sub-microsecond ticks instead of rounding |
| `DateOnly`, `TimeOnly` | TEXT, fixed width, queryable (D-65) | `date`, `time` | a malformed stored value fails the read; PostgreSQL `time` rejects sub-microsecond ticks |

## Conformance suite

- **Available:** one provider-neutral suite (`tests/Frelis.SPO.Tests.Conformance`) that SQLite and PostgreSQL both
  run, plus injection regression cases and golden SQL per provider.
- **Planned (step F24, card P1.F24.3, D-95):** the suite becomes a package a provider outside this repository can
  run. A provider implements one fixture; every conformance class states the capability it needs, and a provider that
  lacks it gets the class skipped with the reason shown, never silently passed.
- **Planned (card P1.F24.2):** the provider contract is frozen and documented, with a guide for provider authors.
  Frelis SPO then adds members to these contracts only with default implementations (D-64).

## Other databases

SQLite, PostgreSQL and SQL Server are built and kept in this repository, free (D-95). After `10.0.0`: MySQL and
MariaDB, Oracle, IBM Db2, one per minor release (D-126). Any other database comes as a community package built against
the documented contract and the public conformance suite.

## Not offered

A provider that emulates a missing guarantee on the client; vendor SDKs in cloud integrations (D-102); a mock
database for tests.
