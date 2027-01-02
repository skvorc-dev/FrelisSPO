# Providers

**Status: tested** for SQLite and PostgreSQL through one shared conformance suite. The SQL Server provider ships since
`0.1.0-alpha.6` as an experimental provider; the shared suite runs on it too, and its [known limits](../../site/sql-server.md#known-limits)
are listed. The provider author contract below covers
portable row access, querying, transactions and schema checks. The shared conformance tests ship as `Frelis.SPO.Conformance`.

What a database provider must offer, how its capabilities are declared and checked, and how the three in-repository
providers differ. User guides: [site/postgresql.md](../../site/postgresql.md).

## Division of work — Available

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

## The three providers

| | SQLite | PostgreSQL | SQL Server |
|---|---|---|---|
| Status | Available | Available | Available, experimental (see [SQL Server](../../site/sql-server.md)) |
| Package | `Frelis.SPO.Provider.SQLite` | `Frelis.SPO.Provider.PostgreSQL` | `Frelis.SPO.Provider.SqlServer` |
| Driver | `Microsoft.Data.Sqlite` | Npgsql | `Microsoft.Data.SqlClient` |
| Versions | 3.35 or newer for migrations | — | SQL Server 2022 and newer, Azure SQL Database, Azure SQL Managed Instance |
| Isolation | serializable | read committed | snapshot isolation required; activation refuses a database without it |
| Row locks | none; a block holds the database write lock | `FOR SHARE`, `FOR NO KEY UPDATE`, `NOWAIT`; `lock_timeout` | `WITH (REPEATABLEREAD, ROWLOCK)`, `WITH (UPDLOCK, ROWLOCK)`, `NOWAIT`; `LOCK_TIMEOUT` |
| Savepoints | `SAVEPOINT`, `RELEASE`, `ROLLBACK TO` | the same | `SAVE TRANSACTION`, `ROLLBACK TRANSACTION <name>`; no release |
| `Guid` | 16-byte BLOB, big-endian (or text) | `uuid` | `uniqueidentifier` with a fixed byte permutation, so version-7 values insert in time order |
| `decimal` | text, or a scaled integer with `[SpoPrecision]` | `numeric` | `decimal(p, s)`; `[SpoPrecision]` required, at most 28 |
| Text | ordinal by construction | deterministic collation | `nvarchar` with a binary collation; trailing spaces fail closed; text in a key, a unique key or a reference is `nvarchar(450)` until `[SpoMaxLength]` exists |
| Stored procedures | none (a model that declares one fails at activation) | later | later |
| Creates a missing database | file is created | In `CreateOrCheck` and `Migrate` | In `CreateOrCheck` and `Migrate`, with a connection string |

Where a database behaves differently, the provider closes the difference or fails closed with a typed error. Nothing
differs silently.

Storage formats (`UseStorageFormats`) apply only where the provider has no native type for the value: they choose
the stored form on SQLite; on PostgreSQL and SQL Server a `Guid` stays `uuid` / `uniqueidentifier` and a `DateTime` or
`DateTimeOffset` stays the native timestamp type, whatever the format says. One model configuration therefore works on
every provider: a model with text formats checks clean against a PostgreSQL or SQL Server database created without them.
Enum formats apply everywhere, since no provider has a native enum type. A schema difference always names its column; a
key difference names the key's columns.

## Connections

- **A connection string** per provider — Available.
- **An application-owned connection source** (for example the application's own data source object), keeping its
  pooling and settings — Available on PostgreSQL.
- **The connection-opened hook**: application code runs on every connection Frelis SPO opens, before any of its
  SQL. A documented trust boundary — Available on SQLite.
- **An ObjectSpace on the application's connection and transaction** — Available, experimental
  ([ObjectSpace](objectspace.md)).
- **Provider factories and keys.** Each provider package has an
  `ISpoProviderFactory` with a `Key` (`sqlite`, `postgresql`, `sqlserver`) and `Create(SpoProviderSettings)`. The settings
  are the connection string (`SpoProviderSettings.ConnectionStringKey`) and the provider's own keys, which ignore case. A factory
  refuses a key it does not know, a missing connection string or a value it cannot use (`SPO1135`), naming the key and never
  the value. A source generator in each application that references a provider package and Core emits a module initializer
  that calls `SpoProviderRegistry.Register`, so `SpoDataLayerOptions.UseProvider(key, settings)` and the `Database` key in
  configuration find the provider. An unknown key is `SPO1133`, which lists the registered keys; a second factory type under
  the same key is `SPO1134`. `UseProvider(factory, settings)` needs no registration. What a provider built from settings
  owns (the PostgreSQL data source) is disposed with the factory; what the application passed in never is. No connection string ever appears in a message,
  log line or trace event. User guide: [Configuration](../../site/configuration.md).

## Execution and connection security — Available (SQLite, PostgreSQL)

What the two built providers do today, and what stays the application's choice.

**SQLite (`Microsoft.Data.Sqlite`)**
- Its async methods complete synchronously: the driver has no real async I/O. `…Async` calls are safe to use but do
  not free a thread while the database works.
- Every connection Frelis SPO opens gets `foreign_keys=ON` and a 5-second busy timeout; file databases also get the
  WAL journal. A connection the application passes in keeps its journal mode and timeout.
- One writer at a time. With WAL, readers do not block the writer, but a long-running read delays checkpoints, so the
  WAL file grows until the read ends. A second writer waits for the busy timeout and then fails.
- Isolation is serializable.

**PostgreSQL (Npgsql)**
- Async calls are real async I/O.
- Isolation is read committed; the optimistic version check is the guarantee against lost updates.
- Frelis SPO does not choose TLS settings: they come from the application's connection string or `NpgsqlDataSource`
. Use `SSL Mode=VerifyFull` with a trusted root certificate in production. `Prefer` and `Require`
  encrypt but do not verify the server, so they do not stop a man-in-the-middle.

**Both**
- Values are always parameters; identifiers come from validated metadata ([query-security](query-security.md)).
- Credentials never belong in code, samples or logs; tests use `:memory:`, temp files or throwaway containers.
- The connection-opened hook runs application code on every connection: a documented trust boundary, like
  raw SQL.

**Date and time contract**

| Type | SQLite (default) | PostgreSQL | Rule |
|---|---|---|---|
| `DateTime` | INTEGER UTC ticks, or `TextUtc` | `timestamptz` | must be UTC when saved; a non-UTC value is rejected, never converted; PostgreSQL keeps microseconds and rejects finer ticks instead of rounding |
| `DateTimeOffset` | TEXT round-trip (offset kept, not queryable) or `TextUtc` | `timestamptz` | `TextUtc` and PostgreSQL reject a non-zero offset and sub-microsecond ticks instead of rounding |
| `DateOnly`, `TimeOnly` | TEXT, fixed width, queryable | `date`, `time` | a malformed stored value fails the read; PostgreSQL `time` rejects sub-microsecond ticks |

## Conformance suite

- **Available:** one provider-neutral suite (`tests/Frelis.SPO.Tests.Conformance`) that SQLite and PostgreSQL both
  run, plus injection regression cases and golden SQL per provider.
- Build `Frelis.SPO.Conformance` from this repository and reference the same version as the libraries under test.
  The fixture declares the provider's capabilities. The runner reports unsupported suites as skipped and names the
  missing capability. The package includes the entity model, injection and isolation cases, and a golden-file helper.
- The package-only adapter in [ProviderAdapter](../../tests/PackageSmoke/ProviderAdapter/Program.cs) exercises the public interfaces
  against SQLite. The shared ObjectSpace and query classes run through this adapter. The provider guide shows how to run them.
  [Provider author guide](https://spo.frelis.dev/provider-guide.html)

## Other databases

SQLite, PostgreSQL and SQL Server are built and kept in this repository, free. After `10.0.0`: MySQL and
MariaDB, Oracle, IBM Db2, one per minor release. Any other database comes as a community package built against
the documented contract and the public conformance suite.

## Not offered

A provider that emulates a missing guarantee on the client; vendor SDKs in cloud integrations; a mock
database for tests.

## The provider author contract

These interfaces and their documented portable behavior form the provider contract. A provider can implement the public boxed
row and portable query paths using its own storage engine. Frelis SPO adds an interface member only with a default implementation.
A default must keep existing behavior or refuse a guarantee the provider cannot supply.

| Public seam | Provider obligation |
|---|---|
| `ISpoProvider` and `ISpoProviderFactory` | Declare only enforced capabilities and actual limits. Apply connection configuration before operations start. Honor cancellation on network opens. Factory keys are stable, and factory errors name settings without their values. |
| `ISpoConnection.EnsureSchema…` | `CreateOrCheck` creates an empty database or checks the existing schema. `CheckOnly` inspects the existing schema without changing it. Compare the portable storage shape and return typed differences. |
| `ReadRow…` | Bind every key component in primary-key order. Return the row in schema column order or null for a missing row. A SQL NULL and an empty string have distinct meanings. |
| `Insert…` | Bind the supplied values by schema column. Report database-generated values in schema column order. Keep the write on the supplied transaction. |
| `Update…` and `Delete…` | Apply the supplied key and, where present, original version in one statement. Return one for a matched row and zero for a missing row or version mismatch. Do not retry a concurrency failure as a new update. |
| `Query…` and `Stream…` | Apply the portable predicate, projection, ordering and window in storage. Bind values and quote validated identifiers. Honor the requested order of nulls and ordinal text comparison. The default streams buffer through the matching query operation. |
| `Count…`, `Any…` and `Aggregate…` | Apply the same predicate and window as the corresponding query, including the requested aggregate's null behavior. Return the requested result in its documented CLR representation. |
| `BeginTransaction…` and `ISpoTransaction` | Reads on the connection participate in its transaction. A successful commit makes all writes visible. A failed operation rolls back together with the other writes. If the driver cannot tell whether a commit took effect, Core reports the uncertain result. |
| Savepoint members and `SpoSavepoint` | Use the supplied savepoint identity. Rollback restores the point's state, preserves prior work, and ends the savepoint. Release ends it and retains its work without committing the transaction. An unsupported savepoint fails with the typed missing-capability error. |
| `TakeNumbers…` and `SpoNumberRequest` | Assign a block in the caller's transaction for the named series. Both the allocated numbers and the inserted rows roll back together. The optional sequential-number API defaults to refusal. |
| `ISpoRowReader` and `ISpoRowWriter` | Interpret a slot through its bound column map. Preserve absent versus null values, use the requested CLR type, and bind writes. A non-nullable column that stores NULL gets a typed read error. The optimized driver-to-Core binding remains internal. |
| `ISpoAdoptionReader` | Serve the restricted text probe passed by migration adoption. Return one nullable text result. The driver-side catalog and migration replay integration remains internal. |

Construct provider errors with the localized public constraint and retry exception constructors documented below. Put the original
driver exception in `InnerException` for local diagnostics. Use only validated table, column and constraint names in the public
properties. Preserve the direction of a failure: an ordinary lock conflict is different from a retryable deadlock or serialization
error. Mark a transient error as before-send only where the driver can guarantee the operation never reached the database.

Core exposes three provider diagnostics. Call `SpoValueException.NullInNotNull(table, column)` for a stored NULL where a
reader requires a value, `SpoValueException.StoredValueInvalid(table, column)` for an invalid stored representation, and
`SpoQueryNotSupportedException.ForOperator(operatorName)` for an unsupported query operation. Pass names from the
validated schema or the logical operator. Specific driver value translations used only by the built-in providers remain
internal.

### Capability declarations

A provider advertises only the guarantees it can enforce end to end.

| Capability | Guarantee |
|---|---|
| `AtomicSaveChanges` | All writes belonging to one commit succeed or roll back together. |
| `TenantPolicy` | Every affected statement enforces its tenant and active company scope, including the keys and references that carry that scope. |
| `RowPolicy` | Every affected query applies the registered row filters in the database. |
| `FieldPolicy` | A denied field occupies its original projection slot as SQL NULL. Any query that would evaluate a denied field is refused. |
| `Savepoints` | A transaction can end or roll back its inner units of work while preserving prior work. |
| `TransactionIsolation` | A transaction starts at its requested isolation level or one that provides a stronger guarantee. |
| `RowLocks` | The requested read acquires the required lock and holds it for the transaction; a stronger lock is allowed where it fulfills the mode. |
| `Schemas` | Objects can be stored in named schemas and are read or written with their validated schema qualifier. |

Transactional DDL means the schema changes and their migration history succeed or roll back as one unit. A provider cannot
advertise a capability through a default that only throws. When a capability is required, model admission or the operation's
capability check throws `SpoCapabilityMissingException` before using the unsupported guarantee.

### In-repository integration seams

| Internal integration | Consequence for an external provider |
|---|---|
| `ISqlDialect`, `ISqlDialectProvider` and `ISqlRendererProvider` | Write a renderer for the public `SpoQuery` tree. The Core SQL renderer, `ToSqlString` and view binding rely on the internal dialect. Each in-repository provider keeps its own SQL golden files. |
| Optimized row connections and statement caches | Implement the boxed key and query contracts. The generated typed interfaces are public, while Core's slot binding and provider command cache remain in-repository integrations. |
| Typed migration history, replay, repair, SQL renderers and catalog hooks | Implement public schema creation and checks. The built-in migration engine, script emission and catalog integration use internal seams, so document which of these features your provider can offer. |
| Raw SQL, bulk writes, connection adoption, row-lock hooks and transaction resilience details | Advertise only capabilities exposed through a public contract you implement. These integrations require Core's internal adapters, so a plain community provider cannot use the built-in paths. |
| Database file-content streaming | The optimized storage and streaming hooks are internal. An application can use the separate public `ISpoFileStore` contract for external content storage. |

### Public member index

The index is generated from the API baselines. Abstractions names below are relative to `Frelis.SPO.Abstractions`. Refresh it with
`python3 scripts/provider_contract_reference.py --write` when updating a provider contract.

<!-- provider-contract-api:start -->

#### Provider, connection and transaction contracts

```text
Providers.ISpoConnection
Providers.ISpoConnection.Aggregate(Query.SpoQuery! query, Query.SpoAggregate aggregate, string! column) -> object?
Providers.ISpoConnection.AggregateAsync(Query.SpoQuery! query, Query.SpoAggregate aggregate, string! column, System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.Task<object?>!
Providers.ISpoConnection.Any(Query.SpoQuery! query) -> bool
Providers.ISpoConnection.AnyAsync(Query.SpoQuery! query, System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.Task<bool>!
Providers.ISpoConnection.BeginTransaction() -> Providers.ISpoTransaction!
Providers.ISpoConnection.BeginTransaction(Providers.SpoTransactionStart start) -> Providers.ISpoTransaction!
Providers.ISpoConnection.BeginTransactionAsync(Providers.SpoTransactionStart start, System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.Task<Providers.ISpoTransaction!>!
Providers.ISpoConnection.BeginTransactionAsync(System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.Task<Providers.ISpoTransaction!>!
Providers.ISpoConnection.Count(Query.SpoQuery! query) -> long
Providers.ISpoConnection.CountAsync(Query.SpoQuery! query, System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.Task<long>!
Providers.ISpoConnection.Delete(Providers.ISpoTransaction! transaction, Schema.SchemaTable! table, Entities.SpoKeyValue! key, string? versionColumn = null, long? expectedVersion = null) -> int
Providers.ISpoConnection.DeleteAsync(Providers.ISpoTransaction! transaction, Schema.SchemaTable! table, Entities.SpoKeyValue! key, string? versionColumn, long? expectedVersion, System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.Task<int>!
Providers.ISpoConnection.EnsureSchema(Schema.SchemaModel! model, Schema.SpoSchemaMode mode) -> void
Providers.ISpoConnection.EnsureSchemaAsync(Schema.SchemaModel! model, Schema.SpoSchemaMode mode, System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.Task!
Providers.ISpoConnection.Insert(Providers.ISpoTransaction! transaction, Schema.SchemaTable! table, System.Collections.Generic.IReadOnlyList<object?>! values) -> System.Collections.Generic.IReadOnlyList<object?>!
Providers.ISpoConnection.InsertAsync(Providers.ISpoTransaction! transaction, Schema.SchemaTable! table, System.Collections.Generic.IReadOnlyList<object?>! values, System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<object?>!>!
Providers.ISpoConnection.Query(Query.SpoQuery! query) -> System.Collections.Generic.IReadOnlyList<System.Collections.Generic.IReadOnlyList<object?>!>!
Providers.ISpoConnection.QueryAsync(Query.SpoQuery! query, System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<System.Collections.Generic.IReadOnlyList<object?>!>!>!
Providers.ISpoConnection.ReadRow(Schema.SchemaTable! table, Entities.SpoKeyValue! key) -> System.Collections.Generic.IReadOnlyList<object?>?
Providers.ISpoConnection.ReadRowAsync(Schema.SchemaTable! table, Entities.SpoKeyValue! key, System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<object?>?>!
Providers.ISpoConnection.Stream(Query.SpoQuery! query) -> System.Collections.Generic.IEnumerable<System.Collections.Generic.IReadOnlyList<object?>!>!
Providers.ISpoConnection.StreamAsync(Query.SpoQuery! query, System.Threading.CancellationToken cancellationToken) -> System.Collections.Generic.IAsyncEnumerable<System.Collections.Generic.IReadOnlyList<object?>!>!
Providers.ISpoConnection.TakeNumbers(Providers.ISpoTransaction! transaction, Providers.SpoNumberRequest! request) -> long
Providers.ISpoConnection.TakeNumbersAsync(Providers.ISpoTransaction! transaction, Providers.SpoNumberRequest! request, System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.Task<long>!
Providers.ISpoConnection.Update(Providers.ISpoTransaction! transaction, Schema.SchemaTable! table, Entities.SpoKeyValue! key, System.Collections.Generic.IReadOnlyList<Providers.SpoColumnValue>! changes, string? versionColumn, long? expectedVersion) -> int
Providers.ISpoConnection.UpdateAsync(Providers.ISpoTransaction! transaction, Schema.SchemaTable! table, Entities.SpoKeyValue! key, System.Collections.Generic.IReadOnlyList<Providers.SpoColumnValue>! changes, string? versionColumn, long? expectedVersion, System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.Task<int>!
Providers.ISpoProvider
Providers.ISpoProvider.Capabilities.get -> System.Collections.Generic.IReadOnlySet<Providers.SpoCapability>!
Providers.ISpoProvider.HasConnectionSource.get -> bool
Providers.ISpoProvider.MaxIdentifierLength.get -> int
Providers.ISpoProvider.MaxParameters.get -> int
Providers.ISpoProvider.Name.get -> string!
Providers.ISpoProvider.Open() -> Providers.ISpoConnection!
Providers.ISpoProvider.Open(string! connectionString) -> Providers.ISpoConnection!
Providers.ISpoProvider.OpenAsync(System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.ValueTask<Providers.ISpoConnection!>
Providers.ISpoProvider.OpenAsync(string! connectionString, System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.ValueTask<Providers.ISpoConnection!>
Providers.ISpoProviderFactory
Providers.ISpoProviderFactory.Create(Providers.SpoProviderSettings! settings) -> Providers.ISpoProvider!
Providers.ISpoProviderFactory.Key.get -> string!
Providers.ISpoTransaction
Providers.ISpoTransaction.Commit() -> void
Providers.ISpoTransaction.CommitAsync(System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.Task!
Providers.ISpoTransaction.CreateSavepoint(Providers.SpoSavepoint savepoint) -> void
Providers.ISpoTransaction.CreateSavepointAsync(Providers.SpoSavepoint savepoint, System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.Task!
Providers.ISpoTransaction.Isolation.get -> ObjectSpace.SpoIsolationLevel?
Providers.ISpoTransaction.ReleaseSavepoint(Providers.SpoSavepoint savepoint) -> void
Providers.ISpoTransaction.ReleaseSavepointAsync(Providers.SpoSavepoint savepoint, System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.Task!
Providers.ISpoTransaction.Rollback() -> void
Providers.ISpoTransaction.RollbackAsync(System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.Task!
Providers.ISpoTransaction.RollbackToSavepoint(Providers.SpoSavepoint savepoint) -> void
Providers.ISpoTransaction.RollbackToSavepointAsync(Providers.SpoSavepoint savepoint, System.Threading.CancellationToken cancellationToken) -> System.Threading.Tasks.Task!
Providers.SpoCapability
Providers.SpoCapability.AtomicSaveChanges = 0 -> Providers.SpoCapability
Providers.SpoCapability.FieldPolicy = 3 -> Providers.SpoCapability
Providers.SpoCapability.RowLocks = 6 -> Providers.SpoCapability
Providers.SpoCapability.RowPolicy = 2 -> Providers.SpoCapability
Providers.SpoCapability.Savepoints = 4 -> Providers.SpoCapability
Providers.SpoCapability.Schemas = 7 -> Providers.SpoCapability
Providers.SpoCapability.TenantPolicy = 1 -> Providers.SpoCapability
Providers.SpoCapability.TransactionIsolation = 5 -> Providers.SpoCapability
Providers.SpoCapabilityMissingException
Providers.SpoCapabilityMissingException.Capability.get -> Providers.SpoCapability
Providers.SpoCapabilityMissingException.Code.get -> string!
Providers.SpoCapabilityMissingException.ProviderName.get -> string!
Providers.SpoCapabilityMissingException.SpoCapabilityMissingException(Providers.SpoCapability capability, string! providerName) -> void
Providers.SpoColumnValue
Providers.SpoColumnValue.Column.get -> string!
Providers.SpoColumnValue.Column.init -> void
Providers.SpoColumnValue.Deconstruct(out string! Column, out object? Value) -> void
Providers.SpoColumnValue.Equals(Providers.SpoColumnValue other) -> bool
Providers.SpoColumnValue.SpoColumnValue() -> void
Providers.SpoColumnValue.SpoColumnValue(string! Column, object? Value) -> void
Providers.SpoColumnValue.Value.get -> object?
Providers.SpoColumnValue.Value.init -> void
Providers.SpoNumberRequest
Providers.SpoNumberRequest.<Clone>$() -> Providers.SpoNumberRequest!
Providers.SpoNumberRequest.Count.get -> int
Providers.SpoNumberRequest.Count.init -> void
Providers.SpoNumberRequest.Counters.get -> Schema.SchemaTable!
Providers.SpoNumberRequest.Counters.init -> void
Providers.SpoNumberRequest.Deconstruct(out Schema.SchemaTable! Counters, out Schema.SchemaTable! Table, out string! NumberColumn, out System.Collections.Generic.IReadOnlyList<Providers.SpoColumnValue>! Series, out System.Guid EntityId, out int FieldNumber, out string! SeriesKey, out int Count) -> void
Providers.SpoNumberRequest.EntityId.get -> System.Guid
Providers.SpoNumberRequest.EntityId.init -> void
Providers.SpoNumberRequest.Equals(Providers.SpoNumberRequest? other) -> bool
Providers.SpoNumberRequest.Exact.get -> bool
Providers.SpoNumberRequest.Exact.init -> void
Providers.SpoNumberRequest.FieldNumber.get -> int
Providers.SpoNumberRequest.FieldNumber.init -> void
Providers.SpoNumberRequest.Floor.get -> long
Providers.SpoNumberRequest.Floor.init -> void
Providers.SpoNumberRequest.NumberColumn.get -> string!
Providers.SpoNumberRequest.NumberColumn.init -> void
Providers.SpoNumberRequest.Series.get -> System.Collections.Generic.IReadOnlyList<Providers.SpoColumnValue>!
Providers.SpoNumberRequest.Series.init -> void
Providers.SpoNumberRequest.SeriesKey.get -> string!
Providers.SpoNumberRequest.SeriesKey.init -> void
Providers.SpoNumberRequest.SpoNumberRequest(Schema.SchemaTable! Counters, Schema.SchemaTable! Table, string! NumberColumn, System.Collections.Generic.IReadOnlyList<Providers.SpoColumnValue>! Series, System.Guid EntityId, int FieldNumber, string! SeriesKey, int Count) -> void
Providers.SpoNumberRequest.Table.get -> Schema.SchemaTable!
Providers.SpoNumberRequest.Table.init -> void
Providers.SpoProviderFactoryAttribute
Providers.SpoProviderFactoryAttribute.FactoryType.get -> System.Type!
Providers.SpoProviderFactoryAttribute.SpoProviderFactoryAttribute(System.Type! factoryType) -> void
Providers.SpoProviderSettings
Providers.SpoProviderSettings.ConnectionString.get -> string?
Providers.SpoProviderSettings.ContainsKey(string! key) -> bool
Providers.SpoProviderSettings.Count.get -> int
Providers.SpoProviderSettings.GetEnumerator() -> System.Collections.Generic.IEnumerator<System.Collections.Generic.KeyValuePair<string!, string?>>!
Providers.SpoProviderSettings.Keys.get -> System.Collections.Generic.IEnumerable<string!>!
Providers.SpoProviderSettings.SpoProviderSettings(System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string!, string?>>! values) -> void
Providers.SpoProviderSettings.TryGetValue(string! key, out string? value) -> bool
Providers.SpoProviderSettings.Values.get -> System.Collections.Generic.IEnumerable<string?>!
Providers.SpoProviderSettings.this[string! key].get -> string?
Providers.SpoSavepoint
Providers.SpoSavepoint.Depth.get -> int
Providers.SpoSavepoint.Equals(Providers.SpoSavepoint other) -> bool
Providers.SpoSavepoint.Name.get -> string!
Providers.SpoSavepoint.Sequence.get -> int
Providers.SpoSavepoint.SpoSavepoint() -> void
Providers.SpoSavepoint.SpoSavepoint(int depth, int sequence) -> void
Providers.SpoTransactionStart
Providers.SpoTransactionStart.Block.get -> bool
Providers.SpoTransactionStart.Block.init -> void
Providers.SpoTransactionStart.Equals(Providers.SpoTransactionStart other) -> bool
Providers.SpoTransactionStart.Isolation.get -> ObjectSpace.SpoIsolationLevel?
Providers.SpoTransactionStart.LockWait.get -> System.TimeSpan
Providers.SpoTransactionStart.SpoTransactionStart() -> void
Providers.SpoTransactionStart.SpoTransactionStart(System.TimeSpan lockWait) -> void
Providers.SpoTransactionStart.SpoTransactionStart(System.TimeSpan lockWait, ObjectSpace.SpoIsolationLevel? isolation) -> void
const Providers.SpoCapabilityMissingException.ErrorCode = "SPO1001" -> string!
const Providers.SpoProviderSettings.ConnectionStringKey = "ConnectionString" -> string!
override Providers.SpoColumnValue.GetHashCode() -> int
override Providers.SpoNumberRequest.Equals(object? obj) -> bool
override Providers.SpoNumberRequest.GetHashCode() -> int
override Providers.SpoNumberRequest.ToString() -> string!
override Providers.SpoProviderSettings.ToString() -> string!
override Providers.SpoSavepoint.GetHashCode() -> int
override Providers.SpoTransactionStart.GetHashCode() -> int
static Providers.SpoColumnValue.operator !=(Providers.SpoColumnValue left, Providers.SpoColumnValue right) -> bool
static Providers.SpoColumnValue.operator ==(Providers.SpoColumnValue left, Providers.SpoColumnValue right) -> bool
static Providers.SpoNumberRequest.operator !=(Providers.SpoNumberRequest? left, Providers.SpoNumberRequest? right) -> bool
static Providers.SpoNumberRequest.operator ==(Providers.SpoNumberRequest? left, Providers.SpoNumberRequest? right) -> bool
static Providers.SpoProviderSettings.FromConnectionString(string! connectionString) -> Providers.SpoProviderSettings!
static Providers.SpoSavepoint.operator !=(Providers.SpoSavepoint left, Providers.SpoSavepoint right) -> bool
static Providers.SpoSavepoint.operator ==(Providers.SpoSavepoint left, Providers.SpoSavepoint right) -> bool
static Providers.SpoTransactionStart.operator !=(Providers.SpoTransactionStart left, Providers.SpoTransactionStart right) -> bool
static Providers.SpoTransactionStart.operator ==(Providers.SpoTransactionStart left, Providers.SpoTransactionStart right) -> bool
```

#### Row keys

```text
Entities.SpoKeyValue
Entities.SpoKeyValue.Count.get -> int
Entities.SpoKeyValue.Equals(Entities.SpoKeyValue? other) -> bool
Entities.SpoKeyValue.SpoKeyValue(params System.ReadOnlySpan<object!> values) -> void
Entities.SpoKeyValue.ToKeyText() -> string!
Entities.SpoKeyValue.Values.get -> System.Collections.Generic.IReadOnlyList<object!>!
override Entities.SpoKeyValue.Equals(object? obj) -> bool
override Entities.SpoKeyValue.GetHashCode() -> int
override Entities.SpoKeyValue.ToString() -> string!
static Entities.SpoKeyValue.FromGuid(System.Guid value) -> Entities.SpoKeyValue!
static Entities.SpoKeyValue.FromKeyText(string! text, System.Type! keyType) -> Entities.SpoKeyValue!
static Entities.SpoKeyValue.implicit operator Entities.SpoKeyValue!(System.Guid value) -> Entities.SpoKeyValue!
static Entities.SpoKeyValue.implicit operator Entities.SpoKeyValue!(int value) -> Entities.SpoKeyValue!
static Entities.SpoKeyValue.implicit operator Entities.SpoKeyValue!(long value) -> Entities.SpoKeyValue!
static Entities.SpoKeyValue.implicit operator Entities.SpoKeyValue!(string! value) -> Entities.SpoKeyValue!
static Entities.SpoKeyValue.operator !=(Entities.SpoKeyValue? left, Entities.SpoKeyValue? right) -> bool
static Entities.SpoKeyValue.operator ==(Entities.SpoKeyValue? left, Entities.SpoKeyValue? right) -> bool
```

#### Transaction isolation and row locks

```text
ObjectSpace.SpoIsolationLevel
ObjectSpace.SpoIsolationLevel.ReadCommitted = 0 -> ObjectSpace.SpoIsolationLevel
ObjectSpace.SpoIsolationLevel.RepeatableRead = 1 -> ObjectSpace.SpoIsolationLevel
ObjectSpace.SpoIsolationLevel.Serializable = 2 -> ObjectSpace.SpoIsolationLevel
ObjectSpace.SpoLockMode
ObjectSpace.SpoLockMode.Exclusive = 2 -> ObjectSpace.SpoLockMode
ObjectSpace.SpoLockMode.None = 0 -> ObjectSpace.SpoLockMode
ObjectSpace.SpoLockMode.Shared = 1 -> ObjectSpace.SpoLockMode
```

#### Typed row access

```text
Data.ISpoRowReader
Data.ISpoRowReader.GetBoolean(int slot) -> bool
Data.ISpoRowReader.GetByte(int slot) -> byte
Data.ISpoRowReader.GetBytes(int slot) -> byte[]!
Data.ISpoRowReader.GetDateOnly(int slot) -> System.DateOnly
Data.ISpoRowReader.GetDateTime(int slot) -> System.DateTime
Data.ISpoRowReader.GetDateTimeOffset(int slot) -> System.DateTimeOffset
Data.ISpoRowReader.GetDecimal(int slot) -> decimal
Data.ISpoRowReader.GetDouble(int slot) -> double
Data.ISpoRowReader.GetEnum<TEnum>(int slot) -> TEnum
Data.ISpoRowReader.GetGuid(int slot) -> System.Guid
Data.ISpoRowReader.GetInt16(int slot) -> short
Data.ISpoRowReader.GetInt32(int slot) -> int
Data.ISpoRowReader.GetInt64(int slot) -> long
Data.ISpoRowReader.GetSingle(int slot) -> float
Data.ISpoRowReader.GetString(int slot) -> string!
Data.ISpoRowReader.GetTimeOnly(int slot) -> System.TimeOnly
Data.ISpoRowReader.IsNull(int slot) -> bool
Data.ISpoRowReader.IsPresent(int slot) -> bool
Data.ISpoRowWriter
Data.ISpoRowWriter.WriteBoolean(int slot, bool value) -> void
Data.ISpoRowWriter.WriteByte(int slot, byte value) -> void
Data.ISpoRowWriter.WriteBytes(int slot, byte[]! value) -> void
Data.ISpoRowWriter.WriteDateOnly(int slot, System.DateOnly value) -> void
Data.ISpoRowWriter.WriteDateTime(int slot, System.DateTime value) -> void
Data.ISpoRowWriter.WriteDateTimeOffset(int slot, System.DateTimeOffset value) -> void
Data.ISpoRowWriter.WriteDecimal(int slot, decimal value) -> void
Data.ISpoRowWriter.WriteDouble(int slot, double value) -> void
Data.ISpoRowWriter.WriteEnum<TEnum>(int slot, TEnum value) -> void
Data.ISpoRowWriter.WriteGuid(int slot, System.Guid value) -> void
Data.ISpoRowWriter.WriteInt16(int slot, short value) -> void
Data.ISpoRowWriter.WriteInt32(int slot, int value) -> void
Data.ISpoRowWriter.WriteInt64(int slot, long value) -> void
Data.ISpoRowWriter.WriteNull(int slot) -> void
Data.ISpoRowWriter.WriteSingle(int slot, float value) -> void
Data.ISpoRowWriter.WriteString(int slot, string! value) -> void
Data.ISpoRowWriter.WriteTimeOnly(int slot, System.TimeOnly value) -> void
```

#### Schema model

```text
Schema.SchemaColumn
Schema.SchemaColumn.<Clone>$() -> Schema.SchemaColumn!
Schema.SchemaColumn.Collation.get -> string?
Schema.SchemaColumn.Collation.init -> void
Schema.SchemaColumn.CollationIgnoresCase.get -> bool
Schema.SchemaColumn.CollationIgnoresCase.init -> void
Schema.SchemaColumn.DateTimeFormat.get -> Schema.SpoDateTimeFormat
Schema.SchemaColumn.DateTimeFormat.init -> void
Schema.SchemaColumn.DateTimeOffsetFormat.get -> Schema.SpoDateTimeOffsetFormat
Schema.SchemaColumn.DateTimeOffsetFormat.init -> void
Schema.SchemaColumn.DecimalFormat.get -> Schema.SpoDecimalFormat
Schema.SchemaColumn.DecimalFormat.init -> void
Schema.SchemaColumn.Deconstruct(out string! Name, out Schema.SpoStorageType StorageType, out bool IsNullable, out Schema.SpoGuidFormat GuidFormat, out Schema.SpoDateTimeOffsetFormat DateTimeOffsetFormat, out Schema.SpoDateTimeFormat DateTimeFormat, out Schema.SpoEnumFormat EnumFormat, out System.Collections.Generic.IReadOnlyList<Metadata.SpoEnumMember>? EnumMembers) -> void
Schema.SchemaColumn.EnumFormat.get -> Schema.SpoEnumFormat
Schema.SchemaColumn.EnumFormat.init -> void
Schema.SchemaColumn.EnumMembers.get -> System.Collections.Generic.IReadOnlyList<Metadata.SpoEnumMember>?
Schema.SchemaColumn.EnumMembers.init -> void
Schema.SchemaColumn.Equals(Schema.SchemaColumn? other) -> bool
Schema.SchemaColumn.GuidFormat.get -> Schema.SpoGuidFormat
Schema.SchemaColumn.GuidFormat.init -> void
Schema.SchemaColumn.IsDatabaseFilled.get -> bool
Schema.SchemaColumn.IsDatabaseFilled.init -> void
Schema.SchemaColumn.IsDeleteMarker.get -> bool
Schema.SchemaColumn.IsDeleteMarker.init -> void
Schema.SchemaColumn.IsGenerated.get -> bool
Schema.SchemaColumn.IsGenerated.init -> void
Schema.SchemaColumn.IsLegacyAuditTime.get -> bool
Schema.SchemaColumn.IsLegacyAuditTime.init -> void
Schema.SchemaColumn.IsLegacyType.get -> bool
Schema.SchemaColumn.IsLegacyType.init -> void
Schema.SchemaColumn.IsLockCounter.get -> bool
Schema.SchemaColumn.IsLockCounter.init -> void
Schema.SchemaColumn.IsNullable.get -> bool
Schema.SchemaColumn.IsNullable.init -> void
Schema.SchemaColumn.MaxLength.get -> int?
Schema.SchemaColumn.MaxLength.init -> void
Schema.SchemaColumn.Name.get -> string!
Schema.SchemaColumn.Name.init -> void
Schema.SchemaColumn.Precision.get -> int?
Schema.SchemaColumn.Precision.init -> void
Schema.SchemaColumn.Scale.get -> int?
Schema.SchemaColumn.Scale.init -> void
Schema.SchemaColumn.SchemaColumn(string! Name, Schema.SpoStorageType StorageType, bool IsNullable, Schema.SpoGuidFormat GuidFormat = Schema.SpoGuidFormat.BlobBigEndian, Schema.SpoDateTimeOffsetFormat DateTimeOffsetFormat = Schema.SpoDateTimeOffsetFormat.TextRoundTrip, Schema.SpoDateTimeFormat DateTimeFormat = Schema.SpoDateTimeFormat.Ticks, Schema.SpoEnumFormat EnumFormat = Schema.SpoEnumFormat.Integer, System.Collections.Generic.IReadOnlyList<Metadata.SpoEnumMember>? EnumMembers = null) -> void
Schema.SchemaColumn.StorageType.get -> Schema.SpoStorageType
Schema.SchemaColumn.StorageType.init -> void
Schema.SchemaForeignKey
Schema.SchemaForeignKey.Columns.get -> System.Collections.Generic.IReadOnlyList<string!>!
Schema.SchemaForeignKey.Name.get -> string?
Schema.SchemaForeignKey.Name.init -> void
Schema.SchemaForeignKey.ReferencedColumns.get -> System.Collections.Generic.IReadOnlyList<string!>!
Schema.SchemaForeignKey.ReferencedTable.get -> string!
Schema.SchemaForeignKey.SchemaForeignKey(System.Collections.Generic.IEnumerable<string!>! columns, string! referencedTable, System.Collections.Generic.IEnumerable<string!>! referencedColumns) -> void
Schema.SchemaIndex
Schema.SchemaIndex.Columns.get -> System.Collections.Generic.IReadOnlyList<string!>!
Schema.SchemaIndex.Condition.get -> Schema.SchemaIndexCondition?
Schema.SchemaIndex.IsUnique.get -> bool
Schema.SchemaIndex.Name.get -> string!
Schema.SchemaIndex.SchemaIndex(string! name, System.Collections.Generic.IEnumerable<string!>! columns, bool isUnique = false, Schema.SchemaIndexCondition? condition = null) -> void
Schema.SchemaIndexCondition
Schema.SchemaIndexCondition.And(Schema.SchemaIndexCondition! other) -> Schema.SchemaIndexCondition!
Schema.SchemaIndexCondition.Equals(Schema.SchemaIndexCondition? other) -> bool
Schema.SchemaIndexCondition.SchemaIndexCondition(System.Collections.Generic.IEnumerable<Schema.SchemaIndexTerm>! terms) -> void
Schema.SchemaIndexCondition.Terms.get -> System.Collections.Generic.IReadOnlyList<Schema.SchemaIndexTerm>!
Schema.SchemaIndexOperator
Schema.SchemaIndexOperator.Equal = 1 -> Schema.SchemaIndexOperator
Schema.SchemaIndexOperator.IsNotNull = 0 -> Schema.SchemaIndexOperator
Schema.SchemaIndexOperator.IsNull = 3 -> Schema.SchemaIndexOperator
Schema.SchemaIndexOperator.NotEqual = 2 -> Schema.SchemaIndexOperator
Schema.SchemaIndexTerm
Schema.SchemaIndexTerm.Column.get -> string!
Schema.SchemaIndexTerm.Column.init -> void
Schema.SchemaIndexTerm.Deconstruct(out string! Column, out Schema.SchemaIndexOperator Operator, out object? Value) -> void
Schema.SchemaIndexTerm.Equals(Schema.SchemaIndexTerm other) -> bool
Schema.SchemaIndexTerm.Operator.get -> Schema.SchemaIndexOperator
Schema.SchemaIndexTerm.Operator.init -> void
Schema.SchemaIndexTerm.SchemaIndexTerm() -> void
Schema.SchemaIndexTerm.SchemaIndexTerm(string! Column, Schema.SchemaIndexOperator Operator, object? Value = null) -> void
Schema.SchemaIndexTerm.Value.get -> object?
Schema.SchemaIndexTerm.Value.init -> void
Schema.SchemaModel
Schema.SchemaModel.SchemaModel(System.Collections.Generic.IEnumerable<Schema.SchemaTable!>! tables) -> void
Schema.SchemaModel.Tables.get -> System.Collections.Generic.IReadOnlyList<Schema.SchemaTable!>!
Schema.SchemaTable
Schema.SchemaTable.Columns.get -> System.Collections.Generic.IReadOnlyList<Schema.SchemaColumn!>!
Schema.SchemaTable.ForeignKeys.get -> System.Collections.Generic.IReadOnlyList<Schema.SchemaForeignKey!>!
Schema.SchemaTable.ForeignKeys.init -> void
Schema.SchemaTable.Indexes.get -> System.Collections.Generic.IReadOnlyList<Schema.SchemaIndex!>!
Schema.SchemaTable.Indexes.init -> void
Schema.SchemaTable.Name.get -> string!
Schema.SchemaTable.PrimaryKey.get -> System.Collections.Generic.IReadOnlyList<string!>!
Schema.SchemaTable.Schema.get -> string?
Schema.SchemaTable.SchemaTable(string! name, System.Collections.Generic.IEnumerable<Schema.SchemaColumn!>! columns, System.Collections.Generic.IEnumerable<string!>? primaryKey = null) -> void
Schema.SchemaTable.UniqueKeys.get -> System.Collections.Generic.IReadOnlyList<System.Collections.Generic.IReadOnlyList<string!>!>!
Schema.SchemaTable.UniqueKeys.init -> void
Schema.SpoDateTimeFormat
Schema.SpoDateTimeFormat.TextUtc = 1 -> Schema.SpoDateTimeFormat
Schema.SpoDateTimeFormat.Ticks = 0 -> Schema.SpoDateTimeFormat
Schema.SpoDateTimeOffsetFormat
Schema.SpoDateTimeOffsetFormat.TextRoundTrip = 0 -> Schema.SpoDateTimeOffsetFormat
Schema.SpoDateTimeOffsetFormat.TextUtc = 1 -> Schema.SpoDateTimeOffsetFormat
Schema.SpoDecimalFormat
Schema.SpoDecimalFormat.ScaledInteger = 1 -> Schema.SpoDecimalFormat
Schema.SpoDecimalFormat.Text = 0 -> Schema.SpoDecimalFormat
Schema.SpoEnumFormat
Schema.SpoEnumFormat.Integer = 0 -> Schema.SpoEnumFormat
Schema.SpoEnumFormat.TextCamelCase = 1 -> Schema.SpoEnumFormat
Schema.SpoEnumFormat.TextPascalCase = 2 -> Schema.SpoEnumFormat
Schema.SpoGuidFormat
Schema.SpoGuidFormat.BlobBigEndian = 0 -> Schema.SpoGuidFormat
Schema.SpoGuidFormat.TextLower = 1 -> Schema.SpoGuidFormat
Schema.SpoMigrationStateException
Schema.SpoMigrationStateException.Code.get -> string!
Schema.SpoMigrationStateException.Kind.get -> Schema.SpoMigrationStateKind
Schema.SpoMigrationStateException.Name.get -> string?
Schema.SpoMigrationStateException.OldestSupported.get -> long?
Schema.SpoMigrationStateException.SpoMigrationStateException(Schema.SpoMigrationStateKind kind, string? name = null, long? version = null) -> void
Schema.SpoMigrationStateException.Version.get -> long?
Schema.SpoMigrationStateKind
Schema.SpoMigrationStateKind.BelowOldestSupported = 4 -> Schema.SpoMigrationStateKind
Schema.SpoMigrationStateKind.ChecksumMismatch = 3 -> Schema.SpoMigrationStateKind
Schema.SpoMigrationStateKind.Newer = 2 -> Schema.SpoMigrationStateKind
Schema.SpoMigrationStateKind.NotUnderMigrations = 0 -> Schema.SpoMigrationStateKind
Schema.SpoMigrationStateKind.Pending = 1 -> Schema.SpoMigrationStateKind
Schema.SpoNamingConvention
Schema.SpoNamingConvention.LowerCase = 2 -> Schema.SpoNamingConvention
Schema.SpoNamingConvention.None = 0 -> Schema.SpoNamingConvention
Schema.SpoNamingConvention.SnakeCase = 1 -> Schema.SpoNamingConvention
Schema.SpoSchemaDifference
Schema.SpoSchemaDifference.AcceptedTypes.get -> string?
Schema.SpoSchemaDifference.AcceptedTypes.init -> void
Schema.SpoSchemaDifference.ActualCollation.get -> string?
Schema.SpoSchemaDifference.ActualCollation.init -> void
Schema.SpoSchemaDifference.ActualType.get -> string?
Schema.SpoSchemaDifference.ActualType.init -> void
Schema.SpoSchemaDifference.Column.get -> string?
Schema.SpoSchemaDifference.Column.init -> void
Schema.SpoSchemaDifference.Deconstruct(out Schema.SpoSchemaMismatchKind Kind, out string! Table, out string? Column) -> void
Schema.SpoSchemaDifference.Equals(Schema.SpoSchemaDifference other) -> bool
Schema.SpoSchemaDifference.ExpectedCollation.get -> string?
Schema.SpoSchemaDifference.ExpectedCollation.init -> void
Schema.SpoSchemaDifference.Index.get -> string?
Schema.SpoSchemaDifference.Index.init -> void
Schema.SpoSchemaDifference.Kind.get -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaDifference.Kind.init -> void
Schema.SpoSchemaDifference.SpoSchemaDifference() -> void
Schema.SpoSchemaDifference.SpoSchemaDifference(Schema.SpoSchemaMismatchKind Kind, string! Table, string? Column = null) -> void
Schema.SpoSchemaDifference.Table.get -> string!
Schema.SpoSchemaDifference.Table.init -> void
Schema.SpoSchemaMismatchException
Schema.SpoSchemaMismatchException.Code.get -> string!
Schema.SpoSchemaMismatchException.Column.get -> string?
Schema.SpoSchemaMismatchException.Differences.get -> System.Collections.Generic.IReadOnlyList<Schema.SpoSchemaDifference>!
Schema.SpoSchemaMismatchException.Index.get -> string?
Schema.SpoSchemaMismatchException.Kind.get -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMismatchException.SpoSchemaMismatchException(Schema.SpoSchemaMismatchKind kind, string! table, string? column = null) -> void
Schema.SpoSchemaMismatchException.SpoSchemaMismatchException(System.Collections.Generic.IReadOnlyList<Schema.SpoSchemaDifference>! differences) -> void
Schema.SpoSchemaMismatchException.Table.get -> string!
Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMismatchKind.AuditGuardMissing = 15 -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMismatchKind.CollationVersionChanged = 10 -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMismatchKind.ColumnDiffers = 3 -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMismatchKind.ExtraColumn = 2 -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMismatchKind.ForeignKeyMissing = 7 -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMismatchKind.GeneratedLinkTableHasExtraColumns = 14 -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMismatchKind.IndexDiffers = 6 -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMismatchKind.KeyDiffers = 4 -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMismatchKind.MissingColumn = 1 -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMismatchKind.MissingIndex = 5 -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMismatchKind.MissingSchema = 13 -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMismatchKind.MissingTable = 0 -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMismatchKind.MissingView = 11 -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMismatchKind.TypeRowDiffers = 9 -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMismatchKind.TypeRowMissing = 8 -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMismatchKind.ViewDiffers = 12 -> Schema.SpoSchemaMismatchKind
Schema.SpoSchemaMode
Schema.SpoSchemaMode.CheckOnly = 1 -> Schema.SpoSchemaMode
Schema.SpoSchemaMode.CreateOrCheck = 0 -> Schema.SpoSchemaMode
Schema.SpoSchemaMode.Migrate = 3 -> Schema.SpoSchemaMode
Schema.SpoSchemaMode.RequireCurrent = 2 -> Schema.SpoSchemaMode
Schema.SpoSoftDeletedRowsException
Schema.SpoSoftDeletedRowsException.Code.get -> string!
Schema.SpoSoftDeletedRowsException.Column.get -> string!
Schema.SpoSoftDeletedRowsException.Count.get -> long
Schema.SpoSoftDeletedRowsException.SpoSoftDeletedRowsException(string! table, string! column, long count) -> void
Schema.SpoSoftDeletedRowsException.Table.get -> string!
Schema.SpoStorageFormats
Schema.SpoStorageFormats.DateTime.get -> Schema.SpoDateTimeFormat
Schema.SpoStorageFormats.DateTime.init -> void
Schema.SpoStorageFormats.DateTimeOffset.get -> Schema.SpoDateTimeOffsetFormat
Schema.SpoStorageFormats.DateTimeOffset.init -> void
Schema.SpoStorageFormats.Decimal.get -> Schema.SpoDecimalFormat
Schema.SpoStorageFormats.Decimal.init -> void
Schema.SpoStorageFormats.Enum.get -> Schema.SpoEnumFormat
Schema.SpoStorageFormats.Enum.init -> void
Schema.SpoStorageFormats.Guid.get -> Schema.SpoGuidFormat
Schema.SpoStorageFormats.Guid.init -> void
Schema.SpoStorageFormats.SpoStorageFormats() -> void
Schema.SpoStorageType
Schema.SpoStorageType.Binary = 9 -> Schema.SpoStorageType
Schema.SpoStorageType.Boolean = 0 -> Schema.SpoStorageType
Schema.SpoStorageType.DateOnly = 10 -> Schema.SpoStorageType
Schema.SpoStorageType.DateTime = 7 -> Schema.SpoStorageType
Schema.SpoStorageType.DateTimeOffset = 8 -> Schema.SpoStorageType
Schema.SpoStorageType.Decimal = 3 -> Schema.SpoStorageType
Schema.SpoStorageType.Double = 4 -> Schema.SpoStorageType
Schema.SpoStorageType.Guid = 6 -> Schema.SpoStorageType
Schema.SpoStorageType.Int32 = 1 -> Schema.SpoStorageType
Schema.SpoStorageType.Int64 = 2 -> Schema.SpoStorageType
Schema.SpoStorageType.String = 5 -> Schema.SpoStorageType
Schema.SpoStorageType.TimeOnly = 11 -> Schema.SpoStorageType
const Schema.SpoMigrationStateException.BelowOldestSupportedCode = "SPO1066" -> string!
const Schema.SpoMigrationStateException.ChecksumMismatchCode = "SPO1055" -> string!
const Schema.SpoMigrationStateException.NewerCode = "SPO1043" -> string!
const Schema.SpoMigrationStateException.NotUnderMigrationsCode = "SPO1041" -> string!
const Schema.SpoMigrationStateException.PendingCode = "SPO1042" -> string!
const Schema.SpoSchemaMismatchException.ErrorCode = "SPO1004" -> string!
const Schema.SpoSoftDeletedRowsException.ErrorCode = "SPO1600" -> string!
override Schema.SchemaColumn.Equals(object? obj) -> bool
override Schema.SchemaColumn.GetHashCode() -> int
override Schema.SchemaColumn.ToString() -> string!
override Schema.SchemaIndexCondition.Equals(object? obj) -> bool
override Schema.SchemaIndexCondition.GetHashCode() -> int
override Schema.SchemaIndexTerm.GetHashCode() -> int
override Schema.SpoSchemaDifference.GetHashCode() -> int
static Schema.SchemaColumn.operator !=(Schema.SchemaColumn? left, Schema.SchemaColumn? right) -> bool
static Schema.SchemaColumn.operator ==(Schema.SchemaColumn? left, Schema.SchemaColumn? right) -> bool
static Schema.SchemaIndexCondition.Equal(string! column, bool value) -> Schema.SchemaIndexCondition!
static Schema.SchemaIndexCondition.Equal(string! column, long value) -> Schema.SchemaIndexCondition!
static Schema.SchemaIndexCondition.IsNull(string! column) -> Schema.SchemaIndexCondition!
static Schema.SchemaIndexCondition.NotEqual(string! column, long value) -> Schema.SchemaIndexCondition!
static Schema.SchemaIndexCondition.NotNull(string! column) -> Schema.SchemaIndexCondition!
static Schema.SchemaIndexTerm.operator !=(Schema.SchemaIndexTerm left, Schema.SchemaIndexTerm right) -> bool
static Schema.SchemaIndexTerm.operator ==(Schema.SchemaIndexTerm left, Schema.SchemaIndexTerm right) -> bool
static Schema.SpoSchemaDifference.operator !=(Schema.SpoSchemaDifference left, Schema.SpoSchemaDifference right) -> bool
static Schema.SpoSchemaDifference.operator ==(Schema.SpoSchemaDifference left, Schema.SpoSchemaDifference right) -> bool
```

#### Portable query model

```text
Query.SpoAggregate
Query.SpoAggregate.Average = 3 -> Query.SpoAggregate
Query.SpoAggregate.Count = 4 -> Query.SpoAggregate
Query.SpoAggregate.Exists = 5 -> Query.SpoAggregate
Query.SpoAggregate.Max = 2 -> Query.SpoAggregate
Query.SpoAggregate.Min = 1 -> Query.SpoAggregate
Query.SpoAggregate.Sum = 0 -> Query.SpoAggregate
Query.SpoAndPredicate
Query.SpoAndPredicate.Deconstruct(out Query.SpoPredicate! Left, out Query.SpoPredicate! Right) -> void
Query.SpoAndPredicate.Equals(Query.SpoAndPredicate? other) -> bool
Query.SpoAndPredicate.Left.get -> Query.SpoPredicate!
Query.SpoAndPredicate.Left.init -> void
Query.SpoAndPredicate.Right.get -> Query.SpoPredicate!
Query.SpoAndPredicate.Right.init -> void
Query.SpoAndPredicate.SpoAndPredicate(Query.SpoPredicate! Left, Query.SpoPredicate! Right) -> void
Query.SpoColumnComparisonPredicate
Query.SpoColumnComparisonPredicate.Column.get -> string!
Query.SpoColumnComparisonPredicate.Column.init -> void
Query.SpoColumnComparisonPredicate.Deconstruct(out string! Column, out Query.SpoComparisonOperator Operator, out string! OtherColumn) -> void
Query.SpoColumnComparisonPredicate.Equals(Query.SpoColumnComparisonPredicate? other) -> bool
Query.SpoColumnComparisonPredicate.Operator.get -> Query.SpoComparisonOperator
Query.SpoColumnComparisonPredicate.Operator.init -> void
Query.SpoColumnComparisonPredicate.OtherColumn.get -> string!
Query.SpoColumnComparisonPredicate.OtherColumn.init -> void
Query.SpoColumnComparisonPredicate.SpoColumnComparisonPredicate(string! Column, Query.SpoComparisonOperator Operator, string! OtherColumn) -> void
Query.SpoComparisonOperator
Query.SpoComparisonOperator.Equal = 0 -> Query.SpoComparisonOperator
Query.SpoComparisonOperator.GreaterThan = 4 -> Query.SpoComparisonOperator
Query.SpoComparisonOperator.GreaterThanOrEqual = 5 -> Query.SpoComparisonOperator
Query.SpoComparisonOperator.LessThan = 2 -> Query.SpoComparisonOperator
Query.SpoComparisonOperator.LessThanOrEqual = 3 -> Query.SpoComparisonOperator
Query.SpoComparisonOperator.NotEqual = 1 -> Query.SpoComparisonOperator
Query.SpoComparisonPredicate
Query.SpoComparisonPredicate.Column.get -> string!
Query.SpoComparisonPredicate.Column.init -> void
Query.SpoComparisonPredicate.Deconstruct(out string! Column, out Query.SpoComparisonOperator Operator, out object! Value) -> void
Query.SpoComparisonPredicate.Equals(Query.SpoComparisonPredicate? other) -> bool
Query.SpoComparisonPredicate.Operator.get -> Query.SpoComparisonOperator
Query.SpoComparisonPredicate.Operator.init -> void
Query.SpoComparisonPredicate.SpoComparisonPredicate(string! Column, Query.SpoComparisonOperator Operator, object! Value) -> void
Query.SpoComparisonPredicate.Value.get -> object!
Query.SpoComparisonPredicate.Value.init -> void
Query.SpoConstantPredicate
Query.SpoConstantPredicate.Deconstruct(out bool Value) -> void
Query.SpoConstantPredicate.Equals(Query.SpoConstantPredicate? other) -> bool
Query.SpoConstantPredicate.SpoConstantPredicate(bool Value) -> void
Query.SpoConstantPredicate.Value.get -> bool
Query.SpoConstantPredicate.Value.init -> void
Query.SpoGroupFunction
Query.SpoGroupFunction.Average = 5 -> Query.SpoGroupFunction
Query.SpoGroupFunction.Count = 1 -> Query.SpoGroupFunction
Query.SpoGroupFunction.Key = 0 -> Query.SpoGroupFunction
Query.SpoGroupFunction.Max = 4 -> Query.SpoGroupFunction
Query.SpoGroupFunction.Min = 3 -> Query.SpoGroupFunction
Query.SpoGroupFunction.Sum = 2 -> Query.SpoGroupFunction
Query.SpoGroupOutput
Query.SpoGroupOutput.<Clone>$() -> Query.SpoGroupOutput!
Query.SpoGroupOutput.Column.get -> string?
Query.SpoGroupOutput.Column.init -> void
Query.SpoGroupOutput.Deconstruct(out Query.SpoGroupFunction Function, out string? Column) -> void
Query.SpoGroupOutput.Equals(Query.SpoGroupOutput? other) -> bool
Query.SpoGroupOutput.Function.get -> Query.SpoGroupFunction
Query.SpoGroupOutput.Function.init -> void
Query.SpoGroupOutput.Name.get -> string!
Query.SpoGroupOutput.SpoGroupOutput(Query.SpoGroupFunction Function, string? Column = null) -> void
Query.SpoGrouping
Query.SpoGrouping.<Clone>$() -> Query.SpoGrouping!
Query.SpoGrouping.Deconstruct(out System.Collections.Generic.IReadOnlyList<string!>! Keys, out System.Collections.Generic.IReadOnlyList<Query.SpoGroupOutput!>! Outputs, out Query.SpoPredicate? Having) -> void
Query.SpoGrouping.Equals(Query.SpoGrouping? other) -> bool
Query.SpoGrouping.Having.get -> Query.SpoPredicate?
Query.SpoGrouping.Having.init -> void
Query.SpoGrouping.Keys.get -> System.Collections.Generic.IReadOnlyList<string!>!
Query.SpoGrouping.Keys.init -> void
Query.SpoGrouping.Outputs.get -> System.Collections.Generic.IReadOnlyList<Query.SpoGroupOutput!>!
Query.SpoGrouping.Outputs.init -> void
Query.SpoGrouping.SpoGrouping(System.Collections.Generic.IReadOnlyList<string!>! Keys, System.Collections.Generic.IReadOnlyList<Query.SpoGroupOutput!>! Outputs, Query.SpoPredicate? Having = null) -> void
Query.SpoJoin
Query.SpoJoin.<Clone>$() -> Query.SpoJoin!
Query.SpoJoin.Deconstruct(out Query.SpoQuery! Inner, out string! OuterColumn, out string! InnerColumn) -> void
Query.SpoJoin.Equals(Query.SpoJoin? other) -> bool
Query.SpoJoin.Inner.get -> Query.SpoQuery!
Query.SpoJoin.Inner.init -> void
Query.SpoJoin.InnerColumn.get -> string!
Query.SpoJoin.InnerColumn.init -> void
Query.SpoJoin.OuterColumn.get -> string!
Query.SpoJoin.OuterColumn.init -> void
Query.SpoJoin.SpoJoin(Query.SpoQuery! Inner, string! OuterColumn, string! InnerColumn) -> void
Query.SpoKeyInPredicate
Query.SpoKeyInPredicate.Columns.get -> System.Collections.Generic.IReadOnlyList<string!>!
Query.SpoKeyInPredicate.Columns.init -> void
Query.SpoKeyInPredicate.Deconstruct(out System.Collections.Generic.IReadOnlyList<string!>! Columns, out System.Collections.Generic.IReadOnlyList<System.Collections.Generic.IReadOnlyList<object!>!>! Keys) -> void
Query.SpoKeyInPredicate.Equals(Query.SpoKeyInPredicate? other) -> bool
Query.SpoKeyInPredicate.Keys.get -> System.Collections.Generic.IReadOnlyList<System.Collections.Generic.IReadOnlyList<object!>!>!
Query.SpoKeyInPredicate.Keys.init -> void
Query.SpoKeyInPredicate.SpoKeyInPredicate(System.Collections.Generic.IReadOnlyList<string!>! Columns, System.Collections.Generic.IReadOnlyList<System.Collections.Generic.IReadOnlyList<object!>!>! Keys) -> void
Query.SpoNotPredicate
Query.SpoNotPredicate.Deconstruct(out Query.SpoPredicate! Operand) -> void
Query.SpoNotPredicate.Equals(Query.SpoNotPredicate? other) -> bool
Query.SpoNotPredicate.Operand.get -> Query.SpoPredicate!
Query.SpoNotPredicate.Operand.init -> void
Query.SpoNotPredicate.SpoNotPredicate(Query.SpoPredicate! Operand) -> void
Query.SpoNullCheckPredicate
Query.SpoNullCheckPredicate.Column.get -> string!
Query.SpoNullCheckPredicate.Column.init -> void
Query.SpoNullCheckPredicate.Deconstruct(out string! Column, out bool IsNull) -> void
Query.SpoNullCheckPredicate.Equals(Query.SpoNullCheckPredicate? other) -> bool
Query.SpoNullCheckPredicate.IsNull.get -> bool
Query.SpoNullCheckPredicate.IsNull.init -> void
Query.SpoNullCheckPredicate.SpoNullCheckPredicate(string! Column, bool IsNull) -> void
Query.SpoOrPredicate
Query.SpoOrPredicate.Deconstruct(out Query.SpoPredicate! Left, out Query.SpoPredicate! Right) -> void
Query.SpoOrPredicate.Equals(Query.SpoOrPredicate? other) -> bool
Query.SpoOrPredicate.Left.get -> Query.SpoPredicate!
Query.SpoOrPredicate.Left.init -> void
Query.SpoOrPredicate.Right.get -> Query.SpoPredicate!
Query.SpoOrPredicate.Right.init -> void
Query.SpoOrPredicate.SpoOrPredicate(Query.SpoPredicate! Left, Query.SpoPredicate! Right) -> void
Query.SpoOrdering
Query.SpoOrdering.<Clone>$() -> Query.SpoOrdering!
Query.SpoOrdering.Collation.get -> string?
Query.SpoOrdering.Collation.init -> void
Query.SpoOrdering.Column.get -> string!
Query.SpoOrdering.Column.init -> void
Query.SpoOrdering.Deconstruct(out string! Column, out bool Descending) -> void
Query.SpoOrdering.Descending.get -> bool
Query.SpoOrdering.Descending.init -> void
Query.SpoOrdering.Equals(Query.SpoOrdering? other) -> bool
Query.SpoOrdering.SpoOrdering(string! Column, bool Descending) -> void
Query.SpoPredicate
Query.SpoPredicate.SpoPredicate(Query.SpoPredicate! original) -> void
Query.SpoQuery
Query.SpoQuery.<Clone>$() -> Query.SpoQuery!
Query.SpoQuery.Alias.get -> string?
Query.SpoQuery.Alias.init -> void
Query.SpoQuery.Columns.get -> System.Collections.Generic.IReadOnlyList<string!>?
Query.SpoQuery.Columns.init -> void
Query.SpoQuery.Deconstruct(out Schema.SchemaTable! Table, out Query.SpoPredicate? Where, out System.Collections.Generic.IReadOnlyList<Query.SpoOrdering!>! OrderBy, out int? Skip, out int? Take, out System.Collections.Generic.IReadOnlyList<string!>? Columns) -> void
Query.SpoQuery.Equals(Query.SpoQuery? other) -> bool
Query.SpoQuery.Grouping.get -> Query.SpoGrouping?
Query.SpoQuery.Grouping.init -> void
Query.SpoQuery.Join.get -> Query.SpoJoin?
Query.SpoQuery.Join.init -> void
Query.SpoQuery.OrderBy.get -> System.Collections.Generic.IReadOnlyList<Query.SpoOrdering!>!
Query.SpoQuery.OrderBy.init -> void
Query.SpoQuery.Skip.get -> int?
Query.SpoQuery.Skip.init -> void
Query.SpoQuery.SpoQuery(Schema.SchemaTable! Table, Query.SpoPredicate? Where, System.Collections.Generic.IReadOnlyList<Query.SpoOrdering!>! OrderBy, int? Skip, int? Take, System.Collections.Generic.IReadOnlyList<string!>? Columns = null) -> void
Query.SpoQuery.Table.get -> Schema.SchemaTable!
Query.SpoQuery.Table.init -> void
Query.SpoQuery.Take.get -> int?
Query.SpoQuery.Take.init -> void
Query.SpoQuery.Where.get -> Query.SpoPredicate?
Query.SpoQuery.Where.init -> void
Query.SpoStringMatchKind
Query.SpoStringMatchKind.Contains = 2 -> Query.SpoStringMatchKind
Query.SpoStringMatchKind.EndsWith = 1 -> Query.SpoStringMatchKind
Query.SpoStringMatchKind.StartsWith = 0 -> Query.SpoStringMatchKind
Query.SpoStringMatchPredicate
Query.SpoStringMatchPredicate.Column.get -> string!
Query.SpoStringMatchPredicate.Column.init -> void
Query.SpoStringMatchPredicate.Deconstruct(out string! Column, out Query.SpoStringMatchKind Kind, out string! Text) -> void
Query.SpoStringMatchPredicate.Equals(Query.SpoStringMatchPredicate? other) -> bool
Query.SpoStringMatchPredicate.Kind.get -> Query.SpoStringMatchKind
Query.SpoStringMatchPredicate.Kind.init -> void
Query.SpoStringMatchPredicate.SpoStringMatchPredicate(string! Column, Query.SpoStringMatchKind Kind, string! Text) -> void
Query.SpoStringMatchPredicate.Text.get -> string!
Query.SpoStringMatchPredicate.Text.init -> void
abstract Query.SpoPredicate.<Clone>$() -> Query.SpoPredicate!
override Query.SpoAndPredicate.<Clone>$() -> Query.SpoAndPredicate!
override Query.SpoAndPredicate.Equals(object? obj) -> bool
override Query.SpoAndPredicate.GetHashCode() -> int
override Query.SpoAndPredicate.ToString() -> string!
override Query.SpoColumnComparisonPredicate.<Clone>$() -> Query.SpoColumnComparisonPredicate!
override Query.SpoColumnComparisonPredicate.Equals(object? obj) -> bool
override Query.SpoColumnComparisonPredicate.GetHashCode() -> int
override Query.SpoColumnComparisonPredicate.ToString() -> string!
override Query.SpoComparisonPredicate.<Clone>$() -> Query.SpoComparisonPredicate!
override Query.SpoComparisonPredicate.Equals(object? obj) -> bool
override Query.SpoComparisonPredicate.GetHashCode() -> int
override Query.SpoComparisonPredicate.ToString() -> string!
override Query.SpoConstantPredicate.<Clone>$() -> Query.SpoConstantPredicate!
override Query.SpoConstantPredicate.Equals(object? obj) -> bool
override Query.SpoConstantPredicate.GetHashCode() -> int
override Query.SpoConstantPredicate.ToString() -> string!
override Query.SpoGroupOutput.Equals(object? obj) -> bool
override Query.SpoGroupOutput.GetHashCode() -> int
override Query.SpoGroupOutput.ToString() -> string!
override Query.SpoGrouping.Equals(object? obj) -> bool
override Query.SpoGrouping.GetHashCode() -> int
override Query.SpoGrouping.ToString() -> string!
override Query.SpoJoin.Equals(object? obj) -> bool
override Query.SpoJoin.GetHashCode() -> int
override Query.SpoJoin.ToString() -> string!
override Query.SpoKeyInPredicate.<Clone>$() -> Query.SpoKeyInPredicate!
override Query.SpoKeyInPredicate.Equals(object? obj) -> bool
override Query.SpoKeyInPredicate.GetHashCode() -> int
override Query.SpoKeyInPredicate.ToString() -> string!
override Query.SpoNotPredicate.<Clone>$() -> Query.SpoNotPredicate!
override Query.SpoNotPredicate.Equals(object? obj) -> bool
override Query.SpoNotPredicate.GetHashCode() -> int
override Query.SpoNotPredicate.ToString() -> string!
override Query.SpoNullCheckPredicate.<Clone>$() -> Query.SpoNullCheckPredicate!
override Query.SpoNullCheckPredicate.Equals(object? obj) -> bool
override Query.SpoNullCheckPredicate.GetHashCode() -> int
override Query.SpoNullCheckPredicate.ToString() -> string!
override Query.SpoOrPredicate.<Clone>$() -> Query.SpoOrPredicate!
override Query.SpoOrPredicate.Equals(object? obj) -> bool
override Query.SpoOrPredicate.GetHashCode() -> int
override Query.SpoOrPredicate.ToString() -> string!
override Query.SpoOrdering.Equals(object? obj) -> bool
override Query.SpoOrdering.GetHashCode() -> int
override Query.SpoOrdering.ToString() -> string!
override Query.SpoPredicate.Equals(object? obj) -> bool
override Query.SpoPredicate.GetHashCode() -> int
override Query.SpoPredicate.ToString() -> string!
override Query.SpoQuery.Equals(object? obj) -> bool
override Query.SpoQuery.GetHashCode() -> int
override Query.SpoQuery.ToString() -> string!
override Query.SpoStringMatchPredicate.<Clone>$() -> Query.SpoStringMatchPredicate!
override Query.SpoStringMatchPredicate.Equals(object? obj) -> bool
override Query.SpoStringMatchPredicate.GetHashCode() -> int
override Query.SpoStringMatchPredicate.ToString() -> string!
override sealed Query.SpoAndPredicate.Equals(Query.SpoPredicate? other) -> bool
override sealed Query.SpoColumnComparisonPredicate.Equals(Query.SpoPredicate? other) -> bool
override sealed Query.SpoComparisonPredicate.Equals(Query.SpoPredicate? other) -> bool
override sealed Query.SpoConstantPredicate.Equals(Query.SpoPredicate? other) -> bool
override sealed Query.SpoKeyInPredicate.Equals(Query.SpoPredicate? other) -> bool
override sealed Query.SpoNotPredicate.Equals(Query.SpoPredicate? other) -> bool
override sealed Query.SpoNullCheckPredicate.Equals(Query.SpoPredicate? other) -> bool
override sealed Query.SpoOrPredicate.Equals(Query.SpoPredicate? other) -> bool
override sealed Query.SpoStringMatchPredicate.Equals(Query.SpoPredicate? other) -> bool
static Query.SpoAndPredicate.operator !=(Query.SpoAndPredicate? left, Query.SpoAndPredicate? right) -> bool
static Query.SpoAndPredicate.operator ==(Query.SpoAndPredicate? left, Query.SpoAndPredicate? right) -> bool
static Query.SpoColumnComparisonPredicate.operator !=(Query.SpoColumnComparisonPredicate? left, Query.SpoColumnComparisonPredicate? right) -> bool
static Query.SpoColumnComparisonPredicate.operator ==(Query.SpoColumnComparisonPredicate? left, Query.SpoColumnComparisonPredicate? right) -> bool
static Query.SpoComparisonPredicate.operator !=(Query.SpoComparisonPredicate? left, Query.SpoComparisonPredicate? right) -> bool
static Query.SpoComparisonPredicate.operator ==(Query.SpoComparisonPredicate? left, Query.SpoComparisonPredicate? right) -> bool
static Query.SpoConstantPredicate.operator !=(Query.SpoConstantPredicate? left, Query.SpoConstantPredicate? right) -> bool
static Query.SpoConstantPredicate.operator ==(Query.SpoConstantPredicate? left, Query.SpoConstantPredicate? right) -> bool
static Query.SpoGroupOutput.operator !=(Query.SpoGroupOutput? left, Query.SpoGroupOutput? right) -> bool
static Query.SpoGroupOutput.operator ==(Query.SpoGroupOutput? left, Query.SpoGroupOutput? right) -> bool
static Query.SpoGrouping.operator !=(Query.SpoGrouping? left, Query.SpoGrouping? right) -> bool
static Query.SpoGrouping.operator ==(Query.SpoGrouping? left, Query.SpoGrouping? right) -> bool
static Query.SpoJoin.operator !=(Query.SpoJoin? left, Query.SpoJoin? right) -> bool
static Query.SpoJoin.operator ==(Query.SpoJoin? left, Query.SpoJoin? right) -> bool
static Query.SpoKeyInPredicate.operator !=(Query.SpoKeyInPredicate? left, Query.SpoKeyInPredicate? right) -> bool
static Query.SpoKeyInPredicate.operator ==(Query.SpoKeyInPredicate? left, Query.SpoKeyInPredicate? right) -> bool
static Query.SpoNotPredicate.operator !=(Query.SpoNotPredicate? left, Query.SpoNotPredicate? right) -> bool
static Query.SpoNotPredicate.operator ==(Query.SpoNotPredicate? left, Query.SpoNotPredicate? right) -> bool
static Query.SpoNullCheckPredicate.operator !=(Query.SpoNullCheckPredicate? left, Query.SpoNullCheckPredicate? right) -> bool
static Query.SpoNullCheckPredicate.operator ==(Query.SpoNullCheckPredicate? left, Query.SpoNullCheckPredicate? right) -> bool
static Query.SpoOrPredicate.operator !=(Query.SpoOrPredicate? left, Query.SpoOrPredicate? right) -> bool
static Query.SpoOrPredicate.operator ==(Query.SpoOrPredicate? left, Query.SpoOrPredicate? right) -> bool
static Query.SpoOrdering.operator !=(Query.SpoOrdering? left, Query.SpoOrdering? right) -> bool
static Query.SpoOrdering.operator ==(Query.SpoOrdering? left, Query.SpoOrdering? right) -> bool
static Query.SpoPredicate.operator !=(Query.SpoPredicate? left, Query.SpoPredicate? right) -> bool
static Query.SpoPredicate.operator ==(Query.SpoPredicate? left, Query.SpoPredicate? right) -> bool
static Query.SpoQuery.operator !=(Query.SpoQuery? left, Query.SpoQuery? right) -> bool
static Query.SpoQuery.operator ==(Query.SpoQuery? left, Query.SpoQuery? right) -> bool
static Query.SpoStringMatchPredicate.operator !=(Query.SpoStringMatchPredicate? left, Query.SpoStringMatchPredicate? right) -> bool
static Query.SpoStringMatchPredicate.operator ==(Query.SpoStringMatchPredicate? left, Query.SpoStringMatchPredicate? right) -> bool
virtual Query.SpoPredicate.EqualityContract.get -> System.Type!
virtual Query.SpoPredicate.Equals(Query.SpoPredicate? other) -> bool
virtual Query.SpoPredicate.PrintMembers(System.Text.StringBuilder! builder) -> bool
```

#### Adoption probes

```text
Migrations.ISpoAdoptionReader
Migrations.ISpoAdoptionReader.ReadText(string! sql) -> string?
```

#### Provider error mapping

```text
Exceptions.SpoCheckViolationException
Exceptions.SpoCheckViolationException.SpoCheckViolationException(System.Exception? innerException = null, string? table = null, string? constraint = null, System.Collections.Generic.IReadOnlyList<string!>? columns = null, string? entity = null) -> void
Exceptions.SpoConstraintViolationException
Exceptions.SpoConstraintViolationException.Code.get -> string!
Exceptions.SpoConstraintViolationException.Columns.get -> System.Collections.Generic.IReadOnlyList<string!>!
Exceptions.SpoConstraintViolationException.Constraint.get -> string?
Exceptions.SpoConstraintViolationException.Entity.get -> string?
Exceptions.SpoConstraintViolationException.Key.get -> Entities.SpoKeyValue?
Exceptions.SpoConstraintViolationException.Table.get -> string?
Exceptions.SpoDeadlockException
Exceptions.SpoDeadlockException.SpoDeadlockException(System.Exception? innerException = null) -> void
Exceptions.SpoForeignKeyViolationException
Exceptions.SpoForeignKeyViolationException.SpoForeignKeyViolationException(System.Exception? innerException = null, string? table = null, string? constraint = null, System.Collections.Generic.IReadOnlyList<string!>? columns = null, string? entity = null) -> void
Exceptions.SpoLockConflictException
Exceptions.SpoLockConflictException.Code.get -> string!
Exceptions.SpoLockConflictException.SpoLockConflictException(System.Exception? innerException = null) -> void
Exceptions.SpoLockTimeoutException
Exceptions.SpoLockTimeoutException.SpoLockTimeoutException(System.Exception? innerException = null) -> void
Exceptions.SpoNotNullViolationException
Exceptions.SpoNotNullViolationException.SpoNotNullViolationException(System.Exception? innerException = null, string? table = null, string? constraint = null, System.Collections.Generic.IReadOnlyList<string!>? columns = null, string? entity = null) -> void
Exceptions.SpoSerializationException
Exceptions.SpoSerializationException.SpoSerializationException(System.Exception? innerException = null) -> void
Exceptions.SpoTransientException
Exceptions.SpoTransientException.Code.get -> string!
Exceptions.SpoTransientException.Phase.get -> Exceptions.SpoTransientPhase
Exceptions.SpoTransientException.SpoTransientException(System.Exception? innerException = null, Exceptions.SpoTransientPhase phase = Exceptions.SpoTransientPhase.AfterSend) -> void
Exceptions.SpoTransientLockException
Exceptions.SpoTransientLockException.Code.get -> string!
Exceptions.SpoTransientPhase
Exceptions.SpoTransientPhase.AfterSend = 1 -> Exceptions.SpoTransientPhase
Exceptions.SpoTransientPhase.BeforeSend = 0 -> Exceptions.SpoTransientPhase
Exceptions.SpoUniqueViolationException
Exceptions.SpoUniqueViolationException.SpoUniqueViolationException(System.Exception? innerException = null, string? table = null, string? constraint = null, System.Collections.Generic.IReadOnlyList<string!>? columns = null, string? entity = null) -> void
const Exceptions.SpoCheckViolationException.ErrorCode = "SPO1031" -> string!
const Exceptions.SpoConstraintViolationException.ErrorCode = "SPO1027" -> string!
const Exceptions.SpoDeadlockException.ErrorCode = "SPO1114" -> string!
const Exceptions.SpoForeignKeyViolationException.ErrorCode = "SPO1029" -> string!
const Exceptions.SpoLockConflictException.ErrorCode = "SPO1116" -> string!
const Exceptions.SpoLockTimeoutException.ErrorCode = "SPO1113" -> string!
const Exceptions.SpoNotNullViolationException.ErrorCode = "SPO1030" -> string!
const Exceptions.SpoSerializationException.ErrorCode = "SPO1115" -> string!
const Exceptions.SpoTransientException.ErrorCode = "SPO1260" -> string!
const Exceptions.SpoUniqueViolationException.ErrorCode = "SPO1028" -> string!
```

#### Core value and query errors

```text
Frelis.SPO.Core.Data.SpoValueException
Frelis.SPO.Core.Data.SpoValueException.Code.get -> string!
Frelis.SPO.Core.Data.SpoValueException.Column.get -> string!
Frelis.SPO.Core.Data.SpoValueException.Table.get -> string!
Frelis.SPO.Core.Query.SpoQueryNotSupportedException
Frelis.SPO.Core.Query.SpoQueryNotSupportedException.Code.get -> string!
Frelis.SPO.Core.Query.SpoQueryNotSupportedException.Operator.get -> string!
const Frelis.SPO.Core.Data.SpoValueException.DateTimeNotRepresentableCode = "SPO1022" -> string!
const Frelis.SPO.Core.Data.SpoValueException.DateTimeNotUtcCode = "SPO1007" -> string!
const Frelis.SPO.Core.Data.SpoValueException.DateTimeOffsetNotRepresentableCode = "SPO1018" -> string!
const Frelis.SPO.Core.Data.SpoValueException.DecimalNotRepresentableCode = "SPO1039" -> string!
const Frelis.SPO.Core.Data.SpoValueException.EnumValueUnknownCode = "SPO1019" -> string!
const Frelis.SPO.Core.Data.SpoValueException.KeyTooLongCode = "SPO1084" -> string!
const Frelis.SPO.Core.Data.SpoValueException.MatchTextTooLongCode = "SPO1231" -> string!
const Frelis.SPO.Core.Data.SpoValueException.NullInNotNullCode = "SPO1075" -> string!
const Frelis.SPO.Core.Data.SpoValueException.RequiredValueNullCode = "SPO1187" -> string!
const Frelis.SPO.Core.Data.SpoValueException.SeriesKeyTooLongCode = "SPO1123" -> string!
const Frelis.SPO.Core.Data.SpoValueException.StoredValueInvalidCode = "SPO1036" -> string!
const Frelis.SPO.Core.Data.SpoValueException.TextContainsNulCode = "SPO1026" -> string!
const Frelis.SPO.Core.Data.SpoValueException.TextNotUnicodeCode = "SPO1317" -> string!
const Frelis.SPO.Core.Data.SpoValueException.TextTooLongCode = "SPO1077" -> string!
const Frelis.SPO.Core.Data.SpoValueException.TextTrailingSpaceCode = "SPO1105" -> string!
const Frelis.SPO.Core.Data.SpoValueException.TimeOnlyNotRepresentableCode = "SPO1037" -> string!
const Frelis.SPO.Core.Data.SpoValueException.ValueOutsideColumnRangeCode = "SPO1506" -> string!
const Frelis.SPO.Core.Data.SpoValueException.ValueTooLongCode = "SPO1261" -> string!
const Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ErrorCode = "SPO1013" -> string!
static Frelis.SPO.Core.Data.SpoValueException.NullInNotNull(string! table, string! column) -> Frelis.SPO.Core.Data.SpoValueException!
static Frelis.SPO.Core.Data.SpoValueException.StoredValueInvalid(string! table, string! column) -> Frelis.SPO.Core.Data.SpoValueException!
static Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForOperator(string! operatorName) -> Frelis.SPO.Core.Query.SpoQueryNotSupportedException!
```

<!-- provider-contract-api:end -->
