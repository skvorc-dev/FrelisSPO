# PostgreSQL

<!-- spo-feature: provider:postgresql -->
Available since `0.1.0-alpha.1`. Current pre-release: `0.1.0-alpha.11`.

**Status: tested on PostgreSQL.** The behaviour below is covered by `tests/Frelis.SPO.Tests.PostgreSQL`: `PostgreSqlConformance.cs` (all conformance suites), `PostgreSqlCheckOnlyTests.cs`, `PostgreSqlCheckOnlyCollationTests.cs`, `PostgreSqlConnectionHookTests.cs`, and `PostgreSqlSecurityConformance.cs`.

Frelis SPO supports PostgreSQL (version 17 and newer) through the `Frelis.SPO.Provider.PostgreSQL` package, powered by [Npgsql](https://www.npgsql.org/).

## Setup with an NpgsqlDataSource

Use an application-owned `NpgsqlDataSource` to configure connection pooling, authentication, TLS certificates, connection timeouts and search paths. Share one data source across ObjectSpaces and dispose it at application shutdown. Frelis SPO leaves the lifetime of a supplied data source to the application.

```csharp
var settings = new NpgsqlConnectionStringBuilder(connectionString)
{
    MaxAutoPrepare = 50,
    AutoPrepareMinUsages = 2,
};
await using var dataSource = NpgsqlDataSource.Create(settings.ConnectionString);

var provider = new PostgreSqlProvider(dataSource);
var model = new SpoModelBuilder()
    .AddModule<CustomerModule>()
    .Build(provider);

// Opens a connection from the application data source
using var space = model.OpenObjectSpace();
```

Source: `PostgreSqlDatabase.cs` and `PostgreSqlCheckOnlyTests.OpenCheckOnly`.

In a data layer, `o.UsePostgreSql(dataSource)` takes the application's data source, which Frelis SPO never disposes. A layer chosen
by key (`"Database": "postgresql"` with a connection string, see [Configuration](configuration.md)) or `o.UsePostgreSql(connectionString)`
builds its own data source, and the factory disposes it with itself. The settings under `Options` are `SchemaChangeCounter`
(`true` or `false`; see below), `MaintenanceDatabase` (default `postgres`) and `MaxAutoPrepare` (default `50`; see below); any other key is `SPO1135`, which never repeats a value.
Source: `PostgreSqlDataLayerOwnershipTests`, `PostgreSqlDatabaseCreationTests`.

Each `OpenObjectSpace` call opens an `NpgsqlConnection` from the data source, and disposing the ObjectSpace closes and returns the connection to the pool. Because the PostgreSQL provider owns its connection source (`HasConnectionSource` is `true`), `OpenObjectSpace()` is called without arguments; passing a connection string throws `SpoModelException` (`SPO1032`).

### Automatic statement preparation

A data source that Frelis SPO builds through `UsePostgreSql(connectionString)` or the `postgresql` provider key defaults to
`Max Auto Prepare=50` and `Auto Prepare Min Usages=2`. Set `PostgreSqlProviderOptions.MaxAutoPrepare` or the `MaxAutoPrepare`
provider setting to change the limit. If the connection string specifies either Npgsql preparation setting, Npgsql uses the
string as supplied. Set both keys there for a custom threshold and a positive limit. A limit of `0` disables automatic preparation.

A supplied `NpgsqlDataSource` keeps its own settings, including Npgsql's default of `Max Auto Prepare=0`. Set a positive limit
when building the data source, as above, and enable pooling so requests can reuse its physical connections. Npgsql tracks
prepared statements per physical connection. On reuse it sends the session reset with the first command. It uses
`DISCARD ALL` when no statements are prepared and a reset that preserves the prepared statements once the pool is warm.
Keep `No Reset On Close` at its default so session settings do not leak across requests.
See [Npgsql pooled connection reset](https://www.npgsql.org/doc/performance.html#pooled-connection-reset) and
[prepared statements](https://www.npgsql.org/doc/prepare.html).

Set `Max Auto Prepare=0` with a proxy that cannot preserve protocol-level prepared statements. For PgBouncer transaction mode,
check its [prepared statement tracking](https://www.pgbouncer.org/config.html#max_prepared_statements).
The provider checks are `PostgreSqlAutoPrepareTests` and `PostgreSqlPooledGetByKeyTests`.

### Batched updates and deletes: one statement

A commit of consecutive updates (also soft deletes and restores) or real deletes of one shape is sent as one `UPDATE ... FROM unnest(...)` or `DELETE ... USING unnest(...)` statement with array parameters, not one statement per row. The statement text does not depend on the row count, so one prepared command per shape is kept per transaction. The version check still names the row that conflicts or is missing, without a re-run, and the column still refuses a value that is too long or too fine. A table with company scope is not batched this way. See [Data layers](data-layers.md#batched-updates-and-deletes-and-failures-that-name-the-row).

### Creating a missing database

When the provider owns the connection string (`UsePostgreSql(connectionString)` or the `postgresql` provider key) and the target database does not exist yet:
- In `CreateOrCheck` and `Migrate`, Frelis SPO validates the database name from the parsed connection string with its SQL identifier rules (`SPO1003` before any connection or statement runs), connects to `MaintenanceDatabase` (default `postgres`, configurable via `PostgreSqlProviderOptions.MaintenanceDatabase` or the `MaintenanceDatabase` provider setting) with the same credentials, runs `CREATE DATABASE`, and proceeds with schema creation or migrations. Two factories starting at once both succeed (`42P04` / `23505` is treated as already created).
- Encoding and collation stay the server's defaults: Frelis SPO's ordinal string rules use explicit `COLLATE "C"` and do not depend on the database collation on PostgreSQL.
- Missing `create database` rights fail with `SpoModelException` (`SPO1250`), naming the missing right (`create database`) and the database's name, never the connection string.
- `CheckOnly` and `RequireCurrent` never create a database: a missing database fails with `SPO1132` (`DataLayerOpenFailed`).
- With an application-owned `NpgsqlDataSource` (`new PostgreSqlProvider(dataSource)` or `UsePostgreSql(dataSource)`), nothing is created in any mode: the application owns its database (`SPO1251` in `CreateOrCheck` and `Migrate`, `SPO1132` in `CheckOnly` and `RequireCurrent`).

Source: `PostgreSqlDatabaseCreationTests`.

## Type mapping

Frelis SPO maps .NET primitive types to PostgreSQL native types without precision or scale loss:

| .NET ClrType | SQLite storage | PostgreSQL storage | Storage notes |
|---|---|---|---|
| `Guid` | `BLOB` (16 bytes) | `uuid` | Stored as native 16-byte UUID, whatever `SpoGuidFormat` says |
| `string` | `TEXT` | `text` | Collatable text; validated against NUL characters (`SPO1026`) |
| `bool` | `INTEGER` (0 / 1) | `boolean` | Native boolean |
| `int` | `INTEGER` | `integer` | 32-bit signed integer |
| `long` | `INTEGER` | `bigint` | 64-bit signed integer |
| `double` | `REAL` | `double precision` | IEEE 754 64-bit floating point |
| `decimal` | `TEXT`, or `INTEGER` (value × 10^scale) with `SpoDecimalFormat.ScaledInteger` | `numeric`, or `numeric(p,s)` with `[SpoPrecision(p, s)]` | Queryable on PostgreSQL and, as a scaled integer, on SQLite |
| `DateTime` | `INTEGER` (ticks) | `timestamp with time zone` | Stored as UTC `timestamptz`; microsecond precision |
| `DateTimeOffset` | `TEXT` (roundtrip) | `timestamp with time zone` | Stored as UTC `timestamptz`; queryable on PostgreSQL |
| `DateOnly` | `TEXT` (`yyyy-MM-dd`) | `date` | Plain date without time; a malformed stored text fails the read with `SPO1036` |
| `TimeOnly` | `TEXT` (`HH:mm:ss.fffffff`) | `time without time zone` | Time of day with microsecond precision; finer ticks are rejected with `SPO1037`, never rounded |
| `byte[]` | `BLOB` | `bytea` | Binary payload |
| `enum` | `INTEGER` | `integer` | Integer value; or `text` if `SpoEnumFormat.TextCamelCase` or `TextPascalCase` |

Timestamps on PostgreSQL are stored with microsecond resolution (10 ticks = 1 microsecond). Finer ticks raise `SpoValueException`, never rounded: `SPO1022` for a `DateTime`, `SPO1018` for a `DateTimeOffset`, `SPO1037` for a `TimeOnly`. A `DateTimeOffset` with an offset other than zero is refused with `SPO1018` as well, by a commit and by `ExecuteUpdate`, because `timestamptz` does not keep it.

## What differs from SQLite

While Frelis SPO provides portable semantics across both providers, the following characteristics distinguish the PostgreSQL provider:

### 1. Ordinal text collation via COLLATE "C"

PostgreSQL databases can use locale-aware collations, which sort letters differently from an ordinal comparer. In .NET, `StringComparer.Ordinal` compares UTF-16 code units, whereas the PostgreSQL `C` collation compares stored bytes. Without an explicit comparer, LINQ-to-objects string ordering uses the current culture.

For case-sensitive binary ordering of columns without a declared collation:
- DDL creates collatable text columns with `COLLATE "C"`: `"name" text COLLATE "C" NOT NULL`.
- `ORDER BY` queries explicitly append `COLLATE "C"` to collatable text keys: `"name" COLLATE "C" ASC NULLS FIRST`.

Because `COLLATE "C"` is rendered in the query itself, binary ordering is preserved even when opening an existing application table created without an explicit collation:

```csharp
// Table was created by the application with default database collation:
// CREATE TABLE "Shipment" ("Id" uuid PRIMARY KEY, "Code" text NOT NULL, ...);
using var space = model.OpenObjectSpace();

// The query renders: ORDER BY "Code" COLLATE "C" ASC NULLS FIRST
// For these ASCII values, the order is "B", "Z", "a", "b", as with StringComparer.Ordinal.
var ordered = space.Query<Shipment>().OrderBy(s => s.Code).Select(s => s.Code).ToList();
```

Source: `PostgreSqlCheckOnlyCollationTests.OrderByOnCheckOnlyTableWithoutCollateMatchesLinqOrdinalOrder`. Binary UTF-8 order can differ from .NET UTF-16 ordinal order for supplementary characters: U+E000 precedes U+10000 in UTF-8, while .NET ordinal orders U+10000 first. For language-sensitive order, use a declared [collation](text-comparison.md).

### 2. Queryable decimal and timestamptz

By default on SQLite, `decimal` is stored as TEXT and `DateTimeOffset` is stored as round-trip text. Filtering or sorting on those default storage forms raises `SpoQueryNotSupportedException` (`SPO1013`). SQLite also supports queryable scaled-integer decimals and UTC text offsets when configured, as described in [storage formats](existing-databases.md#storage-formats).

On PostgreSQL:
- `decimal` is mapped to native `numeric`, which normalizes scale and precision.
- `DateTime` and `DateTimeOffset` are mapped to `timestamp with time zone` (`timestamptz`).

PostgreSQL allows `decimal` and `DateTimeOffset` columns to be used freely in `Where`, `OrderBy`, `Min`, and `Max`:

```csharp
var minPrice = space.Query<Product>().Min(p => p.Price);
var maxPrice = space.Query<Product>().Max(p => p.Price);
var recent = space.Query<Product>().Where(p => p.Price >= 19.99m && p.CreatedAt > cutoff).ToList();
```

Source: `AggregateTests.DecimalMinAndMaxMatchLinqWhereTheDecimalIsNative`.

`Sum` and `Average` work on `decimal` too. `Average` is the exact `SUM` divided by `COUNT` as a `decimal`, never a floating-point `AVG`. With `[SpoPrecision(p, s)]` the column is created as `numeric(p, s)`, and `CheckOnly` expects exactly that. A value that does not fit is rejected with `SPO1039`, never rounded. Source: `ScaledDecimalColumnTests`, `ScaledDecimalTests.MinMaxSumAndAverageMatchLinqToObjects`.

### 3. Fail-closed on NUL characters in text (SPO1026)

PostgreSQL's text data type is UTF-8 encoded and cannot store the ASCII NUL character (`\0` or `0x00`). Attempting to pass `\0` to PostgreSQL normally results in database error `22021: invalid byte sequence for encoding "UTF8": 0x00`.

Frelis SPO intercepts text parameters before sending SQL to the server. If any string value contains `\0`, `PostgreSqlValueConverter` immediately throws `SpoValueException` with code **`SPO1026`**:

> *"Column '{1}' of table '{0}' got a text value containing the NUL character, which the provider cannot store; nothing was written."*

By design:
- The exception reports only the table and column name, never the hostile input value.
- Nothing is written to the database.
- The ObjectSpace tracking state is rolled back to before the failed call, allowing the application to recover and retry saving valid data.

```csharp
using var space = model.OpenObjectSpace();
var item = space.CreateObject<ValueRecord>();
item.Name = "hostile\0payload";
item.Number = 1;

var ex = Assert.Throws<SpoValueException>(() => space.CommitChanges());
Assert.Equal("SPO1026", ex.Code);
Assert.Equal("ValueRecord", ex.Table);
Assert.Equal("Name", ex.Column);

// Tracking state is rolled back; the space can commit valid items
item.Name = "valid";
space.CommitChanges();
```

Source: `ValueInjectionTests.NulByteInTextIsRejectedByPostgreSql`.

### 4. A text key has a length limit (SPO1084)

A `string` `Id` is a `text` primary key, and PostgreSQL takes about 2700 bytes for one btree index entry (after its own compression of
long values). An insert with a longer key is refused by the server; Frelis SPO maps that refusal to `SpoValueException` `SPO1084`, which
names the table and the column, never the value. Nothing is written and the ObjectSpace stays usable. SQLite has no such limit. Keep
text keys short: a code or a name, not a document.

Source: `KeyAndSystemFieldReviewTests.ATextKeyTooLongForTheIndexIsATypedErrorAndOtherwiseRoundTrips`.

### 5. Transaction isolation and concurrency

- **Default isolation:** PostgreSQL executes transactions under `Read Committed` isolation (SQLite defaults to `Serializable`). A transaction block may ask for `RepeatableRead` or `Serializable` (`SpoTransactionOptions.Isolation`); the transaction then begins at that level.
- **Row locks:** `GetForUpdate` with `SpoLockMode.Exclusive` renders `FOR NO KEY UPDATE`, with `Shared` it renders `FOR SHARE`, and no wait adds `NOWAIT`. `FOR NO KEY UPDATE` is the lock an `UPDATE` of non-key columns takes; it does not block the foreign-key check of another transaction that inserts a row referring to the locked row. The locked read runs behind a savepoint of its own: a lock that cannot be had fails the statement, and without the savepoint that failure would abort the whole transaction.
- **Application role privileges for personal data:** a save uses locked reads along multi-hop subject paths to encrypt a personal
  field or file or check proposed membership under an active processing restriction. Grant the application role `SELECT` on the
  columns used by the locked reads and `UPDATE` on at least one column of each
  intermediate table it locks. PostgreSQL requires this privilege for `FOR SHARE` as well as `FOR NO KEY UPDATE`.
  See [PostgreSQL SELECT privileges](https://www.postgresql.org/docs/current/sql-select.html#SQL-SELECT-DESCRIPTION).
- **Lock wait:** a transaction block runs `SET LOCAL lock_timeout` with its lock wait (10 seconds by default), so every statement of the block is bounded; the setting ends with the transaction. A `GetForUpdate` with its own wait sets it for that statement and puts the block's value back. On the application's own transaction the value the application had is put back when the block ends. A wait of zero for a whole block is one millisecond, because `lock_timeout = 0` means "wait for ever"; no wait for one call is the `NOWAIT` clause.
- **Lock errors:** `55P03` is `SpoLockTimeoutException`, `40P01` is `SpoDeadlockException`, `40001` is `SpoSerializationException` (see [Error handling](error-handling.md#lock-errors-and-retry)).
- **Optimistic concurrency:** Frelis SPO's optimistic version check (the `Version` column of `SPOObject<TKey>` and `SPOBaseObject`, on by default; a `SPOLiteObject<TKey>` has none) provides row-level consistency across multiple writers. If a concurrent save updates or deletes a row, a `SpoConcurrencyException` (`SPO1017`) is thrown and the batch is rolled back.
- **Uncertain commits:** If a connection or server error occurs during the commit phase, Frelis SPO throws `SpoCommitUncertainException` (`SPO1014`) containing the pending changes (`Changes`).

## CheckOnly on PostgreSQL

In `CheckOnly` mode (`SpoSchemaMode.CheckOnly`), Frelis SPO inspects an existing PostgreSQL schema through `information_schema.columns` and `information_schema.table_constraints` without running any DDL:

```csharp
var model = new SpoModelBuilder()
    .AddModule<ShipmentModule>()
    .UseSchemaMode(SpoSchemaMode.CheckOnly)
    .Build(new PostgreSqlProvider(dataSource));

using var space = model.OpenObjectSpace();
```

Source: `PostgreSqlCheckOnlyTests.OpenCheckOnly`.

`CheckOnly` on PostgreSQL:
- **Tolerates application-owned database constructs:** Custom indexes (B-tree, GIN full-text indexes, expression indexes, partial indexes), database functions, triggers, custom collations, and foreign key cascades are preserved without error.
- **Tolerates extra application tables and nullable columns:** Additional application tables and extra nullable or defaulted columns do not fail schema validation.
- **Zero DDL:** No `CREATE`, `ALTER`, or `DROP` statements are executed against the database (proven by catalog fingerprint tests on `pg_class`, `pg_attribute`, `pg_constraint`, and `pg_trigger`).

## Schema check at open and the opt-in schema change counter

**The counter is experimental** ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

By default a model checks the data source's database once, at its first open, and later opens run no schema statement; restart the
application after a migration (see [Existing databases](existing-databases.md#when-the-check-runs)). To find a schema change made outside
Frelis SPO at the next open instead, turn the per-open check on. On PostgreSQL it has three ways of working:

| Way | What each open runs | When |
|-----|---------------------|------|
| Full check | The whole comparison of the model with the catalog | The first open of a database; with the per-open check also after any change, and always in `RequireCurrent` and `Migrate` |
| Catalog fingerprint | One catalog query that hashes what the check compares for the model's tables; an unchanged hash skips the full check | Every open in `CreateOrCheck` and `CheckOnly`, with `SpoModelBuilder.CheckSchemaOnEveryOpen()`; see [Existing databases](existing-databases.md#checking-at-every-open) |
| Schema change counter | One small read of a counter row and of the two event triggers that maintain it; an unchanged counter skips the fingerprint | With `UseSchemaChangeCounter = true` and the administrator's script |

`UseSchemaChangeCounter = true` turns the per-open check on by itself: the counter exists to be read at every open, so the option never
does nothing. `CheckSchemaOnEveryOpen()` is not needed next to it.

The fingerprint query grows with the model, the counter read does not. Use the counter when the model has many tables and the application
opens many ObjectSpaces, and when a database administrator can install an event trigger (it needs a superuser, so some hosted
PostgreSQL services do not allow it). For a small model the fingerprint is already cheap and the counter gains little.

Measured open cost of the three ways on an unchanged schema (median of 200 opens on one connection, PostgreSQL 17 in a local container,
tables of 20 columns; `PostgreSqlSchemaChangeCounterTests.ThreeModesAgreeOnAnUnchangedSchema` with `FRANKENSPO_PG_TIMING=1` prints
these numbers for your server):

| Model tables | Full check | Fingerprint | Counter |
|-------------:|-----------:|------------:|--------:|
| 1 | 4.6 ms | 1.9 ms | 1.6 ms |
| 20 | 12.5 ms | 9.4 ms | 1.5 ms |
| 200 | 26.4 ms | 26.4 ms | 1.4 ms |

### Setting it up

1. A database administrator runs [`docs/sql/postgresql-schema-change-counter.sql`](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/sql/postgresql-schema-change-counter.sql)
   once in each database, as a superuser. It creates the schema `frankenspo` with a one-row counter table, a trigger function and two
   event triggers (`ddl_command_end` and `sql_drop`) that raise the counter on every committed schema change. The script can be run again
   at any time by the same role, and its last section removes everything. Frelis SPO never creates, changes or removes these objects itself.
   The script builds only on objects of the role that runs it: when the schema `frankenspo`, the table or the function already exists and
   belongs to another role, it stops and changes nothing. Look at what is there, drop it or change its owner, and run the script again.
2. The application switches the option on:

```csharp
var provider = new PostgreSqlProvider(dataSource, options => options.UseSchemaChangeCounter = true);
```

### What it guarantees

- **Fail closed.** The counter is trusted only in exactly the form the script leaves: both event triggers on their own events, enabled
  `ALWAYS` without a tag filter and calling the script's function; that function unchanged (its body, `SECURITY DEFINER` and its fixed
  search path); one owner for the schema, the table, the function and the event triggers; a plain table without triggers, rules or
  row-level security, with one row the application's role may read. Otherwise the open reads the fingerprint, exactly as without the
  option; it never opens without a check. The same holds when the script was never run. A script you changed yourself counts as not
  trusted: the function must be the one of the script that ships with your Frelis SPO version, so run the new script after an upgrade.
- **Tampering is seen.** A trigger that was disabled and enabled again, a replaced function, and a counter that was deleted or set by
  hand all count as a change, so the fingerprint is read again.
- **Any schema change costs one fingerprint.** The counter covers the whole database: a change to a table outside the model makes the
  next open read the fingerprint once, finds the model's tables unchanged and carries on.
- **Without the option the counter is never read**, even when the script is installed: the model then checks once at the first open,
  or reads the fingerprint at every open if it was built with `CheckSchemaOnEveryOpen()`.

### What it cannot see

PostgreSQL fires no event trigger in single-user mode, for commands on shared objects (roles and role memberships, databases,
tablespaces), or while a superuser has set `event_triggers = off`. After such maintenance raise the counter by hand with the statement at
the end of the script. Every counted schema change updates the one counter row, so concurrent schema changes in one database wait for each
other until the first commits.

Source: `PostgreSqlSchemaChangeCounterTests` (all three ways with the same outside changes, the fallbacks, the script).

## Application connection hooks and database functions

Because the application owns the `NpgsqlDataSource`, custom database functions, triggers, and constraints can be installed prior to opening an ObjectSpace. Frelis SPO safely interoperates with application-level database logic:

```csharp
// Application initializes database with custom functions and expression indexes:
// CREATE OR REPLACE FUNCTION app_lower(text) RETURNS text LANGUAGE sql IMMUTABLE AS 'SELECT lower($1)';
// CREATE TABLE "Account" ("Id" uuid NOT NULL, "Name" text NOT NULL, PRIMARY KEY ("Id"));
// CREATE UNIQUE INDEX "ux_account_name" ON "Account" (app_lower("Name"));
// CREATE TABLE "Tag" ("Id" serial PRIMARY KEY, "AccountId" uuid NOT NULL REFERENCES "Account" ("Id") ON DELETE CASCADE, "Label" text NOT NULL);

using var space = model.OpenObjectSpace();
space.CreateObject<Account>(id).Name = "Alice";
space.CommitChanges();
```

Source: `PostgreSqlConnectionHookTests.WithApplicationFunctionsAddUniqueViolationAndCascadingDeleteWork`.
