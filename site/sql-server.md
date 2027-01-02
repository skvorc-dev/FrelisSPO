# SQL Server

<!-- spo-feature: provider:sqlserver -->
Available since `0.1.0-alpha.6`. Current pre-release: `0.1.0-alpha.11`.

> **Experimental.** The SQL Server provider is in the package `Frelis.SPO.Provider.SqlServer`, in the tagged builds since `0.1.0-alpha.6`, and [features.json](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/compatibility/features.json) lists it as `experimental`: it is tested against a real server, but it is younger than SQLite and PostgreSQL and its API may change. See the [known limits](#known-limits).

**Status: experimental.** Built: the connection and the transaction, the activation checks, the creation of a missing database, schema creation and the schema check, migrations, reading and writing objects, and the typed constraint errors. The behaviour below is covered by `tests/Frelis.SPO.Tests.SqlServer`, which runs against a real SQL Server 2022. The shared conformance suites run on SQL Server through their wrappers in the test gate. See the [known limits](#known-limits).

The provider is the package `Frelis.SPO.Provider.SqlServer`, on the driver [Microsoft.Data.SqlClient](https://learn.microsoft.com/sql/connect/ado-net/introduction-microsoft-data-sqlclient-namespace).

## Supported servers

- SQL Server 2022 (version 16) and newer.
- Azure SQL Database and Azure SQL Managed Instance. They are recognized by their engine edition. They are **not tested automatically** (no paid cloud resources in the tests); use the [check list](#azure-sql-a-manual-check-list) below.

An older server is refused at the first open with `SPO1095`. Nothing is run on the data before that check.

## Setup

```csharp
var provider = new SqlServerProvider(connectionString, options => options.Schema = "app");
var model = new SpoModelBuilder()
    .AddModule<CustomerModule>()
    .Build(provider);

using var space = model.OpenObjectSpace();
```

- **A connection string** is the usual way. Frelis SPO opens and closes its connections; the driver pools them.
- **A connection factory** (`new SqlServerProvider(() => myConnection)`) leaves the connection string, the credentials and the pooling with the application. Frelis SPO never creates a database through a factory.
- **The application's own connection and transaction:** `model.OpenObjectSpace(connection: connection, transaction: transaction)`. A commit then uses a savepoint inside the application's transaction and never commits or rolls back that transaction itself.
- **`Schema = name`** puts the tables in that schema; the default is `dbo`. The schema must exist: Frelis SPO does not create it.
- **`OnConnectionOpened(hook)`** runs the application's code on each connection Frelis SPO opens. A hook that throws closes the connection (`SPO1023`).

Multiple active result sets are not supported: a connection string that turns them on is refused when the provider is created (`SPO1100`).

## The database Frelis SPO needs

| Setting | Required | Refused with |
|---|---|---|
| Collation of the database | `Latin1_General_100_BIN2` | `SPO1101` |
| `READ_COMMITTED_SNAPSHOT` | `ON` | `SPO1096` |
| `ALLOW_SNAPSHOT_ISOLATION` | `ON` | `SPO1097` |
| Compatibility level | 160 or higher | `SPO1098` |

Frelis SPO leaves these settings of an existing database as configured. It checks them at the first open and refuses to open a database that lacks a required setting.

The binary collation makes text compare by code point, as on SQLite and PostgreSQL: `"a"` and `"A"` are different, and an index orders text the way .NET's ordinal comparison does. The two snapshot settings make readers and writers not block each other.

### Creating the database

With a connection string and the schema mode `CreateOrCheck` or `Migrate`, Frelis SPO creates a missing database with all four settings. If the provider reports `SPO1102`, check the database name, access and availability. A database may exist and still refuse the connection.

To create it yourself:

```sql
CREATE DATABASE [app] COLLATE Latin1_General_100_BIN2;
ALTER DATABASE [app] SET ALLOW_SNAPSHOT_ISOLATION ON;
ALTER DATABASE [app] SET READ_COMMITTED_SNAPSHOT ON;
```

## Type mapping

| .NET | SQL Server | Notes |
|---|---|---|
| `Guid` | `uniqueidentifier` | Stored in a fixed arrangement of its bytes; see [Guids](#guids) |
| `string` | `nvarchar(n)` for a declared length or a column that participates in a key constraint. Ordinary text uses `nvarchar(max)`. | Binary collation. A NUL character is refused (`SPO1026`). See [Text](#text) |
| `bool` | `bit` | |
| `int`, `long` | `int`, `bigint` | |
| `double` | `float(53)` | NaN and the infinities cannot be stored (`SPO1262`) |
| `decimal` | `decimal(p, s)` | **`[SpoPrecision(p, s)]` is required**, with a precision of at most 28 (`SPO1103`) |
| `DateTime` | `datetime2(6)` | UTC, microseconds. A value with finer ticks is refused, never rounded |
| `DateTimeOffset` | `datetime2(6)` | The UTC instant, microseconds. An offset other than zero, or finer ticks, is refused (`SPO1018`), as on PostgreSQL |
| `DateOnly`, `TimeOnly` | `date`, `time(6)` | A `TimeOnly` with ticks finer than a microsecond is refused (`SPO1037`) |
| `byte[]` | `varbinary(max)` | |
| `enum` | `int`, or `nvarchar(128)` with a text format | A member name longer than 128 characters is refused at activation (`SPO1106`) |

### Decimals need a declared size

SQLite and PostgreSQL store a `decimal` without a declared size as it is. SQL Server has no such type, and a default size would round values without a word. So a model with a `decimal` that has no `[SpoPrecision]` is refused at activation (`SPO1103`), before any database is created. A model that should run on all three providers declares the size.

### Text

- **Keys and references.** Without a declared length, a text column in a primary key, unique key or foreign key uses `nvarchar(450)` in a plain model, `nvarchar(442)` in tenant-only or company-only mode, and `nvarchar(434)` when both modes are enabled. A longer value is refused at save with `SPO1077`. A reference with `ForeignKey = false` inherits its target’s declared `[SpoMaxLength]`. If the target has no declaration, the reference uses `nvarchar(max)` and an index on that reference is refused at activation (`SPO1122`). Declare the length on the target class to use a bounded reference. A key or unique key that is wider than SQL Server can index (900 bytes for the primary key, 1 700 for a unique index) is refused at activation with `SPO1104`. Declare a shorter length with `[SpoMaxLength]` for bounded text columns and string keys, for example to fit several columns in one index. Values exceeding that declared length are refused before sending a write. See [Indexes and text length](indexes.md).
- **Trailing spaces.** SQL Server ignores trailing spaces when it compares text: `'A'` equals `'A '`. Frelis SPO closes that difference in two places. A query's text comparison also compares the stored length, so `x.Name == "A"` does not find `"A "`. And in a column of a key, a unique key or a reference, a value that ends in a space is refused at save (`SPO1105`), because the index could not tell it from the value without the space. Other text columns keep their trailing spaces.
- **Text matches up to 1 998 characters.** `StartsWith`, `EndsWith` and `Contains` (and `startswith`, `endswith` and `contains` in a [text or JSON filter](filters.md)) run as `LIKE`, whose pattern SQL Server limits to 8 000 bytes. A text to match that is longer than 1 998 characters is refused with `SPO1231` before any SQL is sent. The message names the table, the column and the limit, never the text. SQLite and PostgreSQL have no such limit. Equality, ordering and `in` take any length.
- **A nullable unique key** is a filtered unique index, so several rows may have no value, as on the other providers.

### Guids

SQL Server orders `uniqueidentifier` values by a byte order of its own, not from the first byte to the last. Frelis SPO therefore stores a Guid with its bytes in a fixed, reversible arrangement, so that the server orders Guids the way their text is ordered. The version-7 Guids Frelis SPO creates then arrive in time order, which keeps the clustered key from fragmenting.

Your objects always hold the normal .NET value. The arrangement only matters when you query the database by hand:

```csharp
Guid stored = SqlServerGuids.ToStored(customer.Id);   // the value as it is in the column
Guid id = SqlServerGuids.FromStored(storedFromSql);   // and back
```

## Migrations

`Migrate`, `RequireCurrent`, `ApplyMigrations`, the migration status and the replay work as on the other providers ([Migrations](migrations.md)). Two things are specific:

- DDL is transactional on SQL Server, so a failing migration leaves nothing behind.
- Two processes that migrate at once are kept apart by an application lock (`sp_getapplock`) that the migration transaction owns.

## Constraint errors

A constraint the database refuses reaches the application as the same typed exception as on the other providers ([Error handling](error-handling.md)):

| SQL Server error | Exception |
|---|---|
| 2627, 2601 (duplicate key) | `SpoUniqueViolationException` |
| 515 (NULL in a required column) | `SpoNotNullViolationException` |
| 547 (reference) | `SpoForeignKeyViolationException` |
| 547 (check constraint) | `SpoCheckViolationException` |
| 8152, 2628 (value too long) | `SpoValueException` (`SPO1261`) |

The driver's message is never shown, because it can quote a value (including the truncated value in error 2628). The exception names the table, the entity and, where the constraint is one Frelis SPO created, the constraint.

## Transactions and row locks

- **Isolation:** a transaction runs at read committed with row versions (`READ_COMMITTED_SNAPSHOT`, which the provider requires). A transaction block may ask for more: `RepeatableRead` is snapshot isolation (`ALLOW_SNAPSHOT_ISOLATION`, also required), so the block reads from one snapshot and readers do not block writers; `Serializable` is `SERIALIZABLE`. SQL Server keeps a transaction's level for the session, so the provider sets the session back to read committed when such a transaction has ended.
- **Savepoints and doomed transactions:** the session keeps statement-level abort (`XACT_ABORT OFF`); a commit inside a block and a block inside a block use `SAVE TRANSACTION` and `ROLLBACK TRANSACTION <name>` (SQL Server has no release statement), and a failed batch rolls back to its run savepoint before re-running row by row. When an error leaves `XACT_STATE()` unusable or invalidates the driver's transaction (a deadlock victim, a snapshot update conflict, a throwing trigger or a lost connection), savepoint rollback fails closed and the block ends with its error without committing.
- **Row locks:** `GetForUpdate` with `SpoLockMode.Exclusive` renders the table hint `WITH (UPDLOCK, ROWLOCK)`, with `Shared` it renders `WITH (REPEATABLEREAD, ROWLOCK)`, and no wait adds `NOWAIT`. An update lock keeps out writers and other update locks, but not a shared lock: a request for `Exclusive` is granted while another transaction holds `Shared`, and the change behind it then waits. The table on the [Transactions](transactions.md#what-each-lock-mode-does-per-provider) page compares the providers.
- **Lock wait:** a transaction block runs `SET LOCK_TIMEOUT` with its lock wait (10 seconds by default). The setting belongs to the session, so the provider reads the previous value first and puts it back when the block ends, whatever its outcome, also on the application's own connection.
- **Raw SQL, bulk statements and spans:** [raw SQL](raw-sql.md) and [bulk statements](bulk.md) work as on the other providers; a raw read needs `AcceptNotEnforcedReadOnly`, because SQL Server has no read-only transaction. A statement gets no span of its own by default, since the driver emits its own (`UseStatementSpans` changes that).
- **Transient phase:** `SpoTransientException.Phase` is `BeforeSend` for the errors raised only while a connection is being made (4060, 10061, 11001, 40613, 40615) and `AfterSend` for other transient server errors. At connection open, a fatal Win32 connection refusal (1225) from Windows SqlClient also maps to `BeforeSend`.
- **Lock and transient errors:** 1222 is `SpoLockTimeoutException`, 1205 is `SpoDeadlockException`, 3960 and 3961 are `SpoSerializationException` (see [Error handling](error-handling.md#lock-errors-and-retry)), and SQL Server / Azure SQL transient cloud and connection errors map to `SpoTransientException` (`SPO1260`). A transaction block retries a `SpoTransientException` before `COMMIT` when `SpoTransactionOptions.Retries` is enabled. Outside a block, a data layer can opt in to `RetryOnTransientError` for buffered reads and commits with a known failure outcome, subject to the [retry rules](resilience.md). An uncertain commit stays `SPO1014`. Under `RepeatableRead` (`SNAPSHOT`), a `GetForUpdate` with `SpoLockMode.Exclusive` on a row changed since the snapshot began raises `SpoSerializationException` (`SPO1115`). A deadlock victim's transaction is rolled back by the server; the block then ends with that error and cannot commit.
- The schema check takes catalog names from a bound JSON parameter and projects each name at the width of SQL Server's catalog
  identifiers. A payload up to 4,000 characters uses `nvarchar(4000)`. A longer payload keeps its full length. The batched
  table-column check matches rows by name, so it avoids sorting them in the database.
- When the first catalog read is missing model tables, `CheckOnly` waits on the schema creation lock and reads the names again.
  `CreateOrCheck` also rechecks an incomplete catalog under that lock. A complete catalog uses the regular read path.
- During schema activation, the provider retries catalog reads after a deadlock when it owns the schema-check transaction.
  These reads wait up to seven seconds per lock and respect a shorter session setting. A catalog lock timeout rolls back the
  check and allows two retries with jitter before returning `SpoLockTimeoutException` (`SPO1113`). The original session wait
  is restored when the check ends. A supplied transaction keeps its settings and receives the typed error so its owner can
  decide what to do. Source: `SqlServerSchemaCheckTests` and `SqlServerCatalogLockWaitTests`.

## Azure SQL: a manual check list

Azure SQL is not part of the automated tests. Before you rely on it, check on your own database:

1. The database was created with the collation `Latin1_General_100_BIN2`. Choose it when the database is created: Frelis SPO does not change it later.
2. `READ_COMMITTED_SNAPSHOT` and `ALLOW_SNAPSHOT_ISOLATION` are on (`SELECT is_read_committed_snapshot_on, snapshot_isolation_state_desc FROM sys.databases WHERE database_id = DB_ID()`).
3. The compatibility level is 160 or higher.
4. The first `OpenObjectSpace` succeeds: all activation checks pass.
5. The SQL Server tests pass against it: set `FRANKENSPO_MSSQL` to a connection string whose login may create databases and run `dotnet test tests/Frelis.SPO.Tests.SqlServer -c Release`.

## File content and protected fields

The database store writes a file as ordered rows of up to 1 MiB. The reader uses SQL Server's sequential access for each
piece and closes the reader between pulls. Protected fields use binary storage. A unique index on a searchable field
filters out null hashes so erased rows can coexist. [File storage and reads](files.md#reading-copying-and-deleting)

## Known limits

- In alpha.6, database-generated keys are unavailable on SQL Server. Since `0.1.0-alpha.7`: SQL Server supports identity keys for new tables, including tenant mode. Existing tables must have a compatible identity column. See `DatabaseKeyTests`, `DatabaseKeyReferenceTests`, `DatabaseKeySchemaTests` and `SqlServerGeneratedKeyMigrationGoldenTests`.
- The legacy delete marker and lock counter mappings remain unavailable on SQL Server. A legacy integer hierarchy type table can be read, but the application must insert missing type rows. See [existing databases](existing-databases.md#existing-integer-hierarchy-type-columns).

SQL Server has installed an update and delete guard on new audit tables since `0.1.0-alpha.6`. The [migration guide](migrations.md#audit-guard-upgrades) explains how to check and reconcile audit guards on an existing schema. Security role seeding also works, including concurrent attempts (`RoleSeedingConcurrencyTests`).

Sources: `SqlServerActivationTests`, `SqlServerActivationRuleTests`, `SqlServerIndexSizeTests`, `SqlServerGuidOrderTests`, `SqlServerRowReaderWriterTests`, `SqlServerDialectTests`, `SqlServerGoldenSqlTests`, `SqlServerSchemaDdlTests`, `SqlServerCheckOnlyTests`, `SqlServerMigrationOperationTests`, `SqlServerConstraintMapTests`, `SqlServerConstraintViolationTests`, `SqlServerInjectionTests`, `SqlServerConnectionHookInjectionTests`, `SqlServerKeyListTests`, `SqlServerStreamingTests`, `SqlServerCounterXactAbortTests`, `SqlServerSequentialRaceTests`, `SqlServerIsolationTests`, `SqlServerRowLockTests`, `SqlServerLockErrorMapTests`, `SqlServerErrorMapTests`, `SqlServerTransientDialectTests`, `SqlServerErrorTests`, `SqlServerInnerCommitTests`.
