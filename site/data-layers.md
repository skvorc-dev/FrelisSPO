# Data layers

<!-- spo-feature: data_layer_configuration -->
Available since `0.1.0-alpha.3`. Current pre-release: `0.1.0-alpha.10`.

An application has one ObjectSpace factory (`ISpoObjectSpaceFactory`). The factory holds one or more data layers. Each layer
binds a model definition to a provider and a database.

**Experimental.** The API may still change before the developer preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

## Default and named layers

```csharp
var definition = new SpoModelBuilder().AddModule<CustomerModule>().AddModule<ArchiveModule>().Define();

await using var factory = SpoDataLayers.Create(d => d
    .Default(definition, o => o.UseSqlite("Data Source=app.db"))
    .Add("archive", definition.Subset<ArchiveModule>(), o => o.UsePostgreSql(archiveSource)));

using var space = factory.CreateObjectSpace();              // the default layer
using var archive = factory.CreateObjectSpace("archive");   // a named layer; names ignore case
```

- Every factory has exactly one default layer. A named layer usually has a **subset** of the definition:
  `definition.Subset<TModule>()` keeps only that module's classes and migration streams. A subset must be closed: a class that
  refers to a class the subset leaves out is `SPO1128`.
- An unknown layer name is `SPO1129`.
- A named layer applies the migration streams of its modules, never the application's own stream `app`.

## What belongs to the definition and what to a layer

| The definition (`SpoModelBuilder`) | A data layer (`SpoDataLayerOptions`) |
|---|---|
| Modules, classes, migrations, baselines, squash points | The provider and its connection |
| Naming convention, table prefix, storage formats, base-object switches | `SchemaMode`, `LockWait`, `ExplicitLoading`, `CheckSchemaOnEveryOpen`, `StatementCacheSize`, `BatchSize` |
| The defaults of the layer options | `AllowSystemObjectSpace` (`false`, the default, makes `CreateSystemObjectSpace` fail with `SPO1131`; set it to `true` to opt in) |

A layer controls how the rules are enforced, never the shape of the columns. Anything that adds or shapes a column belongs to the
definition, so two layers of one definition always describe the same tables. A layer option left `null` takes the definition's value.

## The statement cache

Each data layer keeps one statement cache. It holds the SQL text of **`GetObjectByKey`** on the typed row path (an entity read through its
generated row code, with no query filter on it) and the translation and SQL templates for supported **entity queries, `FindObject` and saved filters**. Since `0.1.0-alpha.7`: coverage also includes reference paths, keyed include loads, offset pages with a total count, server-mode pages, direct cursor pages, and supported projections and grouped queries. Grouped queries and computed projections reuse only the translation; their SQL is rendered on each call. The cache is automatic, bounded, and
safe by construction ([Speed](performance.md#what-is-cached-and-why-a-hit-cannot-be-wrong)):

- **Cached plans hold structure.** The translation key covers the operation, entity, dialect and scope modes. The renderer checks the
  current scope's shape, including company-list buckets and withheld columns. Each execution binds its own filter values, tenant and
  keys. A hit requires the full key to match.
- **Other shapes take ordinary translation.** The cache counts unsupported selectors or group shapes, explicit joins, standalone
  aggregates and get-by-key calls behind a query filter. Filters with searchable protected fields or context values bind through
  the ordinary translator.
- **Size:** `SpoDataLayerOptions.StatementCacheSize` is the number of shapes kept per partition (default 1 024; 0 switches the cache
  off and every read renders as it did before). It is exact least-recently-used per shard.
- **A migration run clears it.** Every `Migrate`, `ApplyMigrations` and `Adopt` starts the layer's cache empty.
- **Tests run in verify mode:** every hit is also rendered cold and compared, so a key that missed an input would fail a test.

Tests: `GetByKeyCacheTests`, `SimpleQueryCacheTests`, `RenderCacheTests`, `StatementCacheLayerTests`, and the unit tests of the cache and the key.

## Connection lifetime

The SQLite provider keeps its connections open between ObjectSpaces, in a data layer and for `model.OpenObjectSpace(connectionString)`; the
page [Shipping an application on SQLite](shipping-sqlite-apps.md#connection-lifetime) says what that means for deleting or replacing the
file, for the connection hook and for `Pooling=False`.

A pooled in-memory connection that has already passed schema validation can use one catalog check on
reuse. A new physical connection starts with a full check. Changes to the catalog force a full check,
as do unpooled or application-owned in-memory connections and checks that need migration, type or
collation records. The same rules apply to synchronous and asynchronous opens.

## Activation

Creating the factory binds each definition to its provider and checks the provider's limits and capabilities. It does no database
work. A layer **activates** once, either at `factory.ActivateAsync()` or at the first database call of one of its ObjectSpaces.
Activation opens the database and checks the schema in the layer's mode. An activation that fails is not remembered: the next call
tries again.

## Who migrates, and when

Migrating is an explicit step that the application runs at install, at upgrade, or as its own command. Configure ordinary startup with `RequireCurrent` so it checks the schema without applying migrations:

```csharp
var status = await factory.GetMigrationStatusAsync();   // read only: creates, stamps and migrates nothing
if (status.State is SpoMigrationState.Empty or SpoMigrationState.Pending)
    await factory.MigrateAsync();
```

The application's normal start uses `SchemaMode` `RequireCurrent`, which refuses an old database. The sample
`samples/SpoExample.Migrate` shows the whole step. See [Migrations](migrations.md) for how to write and scaffold migrations.

## Several instances of one application

Several processes can share one database. Upgrade it with the migration step first, then start the new version. An instance of the
new version that starts against the old database fails its schema check (`RequireCurrent`) until the migration is done. It changes
nothing in the database, so starting it again after the upgrade is enough. Migrations themselves run under a database lock, so two
migration steps started at once never both apply.

## A database per tenant: layers resolved at run time

Experimental. A layer can choose its database each time an ObjectSpace is created, from the ObjectSpace's
execution context. Register it with a resolver instead of a provider:

```csharp
sealed class TenantResolver(TenantCatalog catalog) : ISpoDataLayerResolver
{
    public SpoDataLayerTarget Resolve(SpoDataLayerRequest request)
    {
        var tenant = request.TargetKey ?? request.Context.TenantId!.Value.ToString();
        return SpoDataLayerTarget.FromProviderKey(tenant, "postgresql", catalog.SettingsOf(tenant)); // cached, no database call
    }
}

using var factory = SpoDataLayers.Create(d => d
    .Default(definition, o => o.UsePostgreSql(mainConnectionString))
    .AddResolved("tenants", definition, new TenantResolver(catalog), o => o.MaxResolvedLayers = 256));

await using var space = factory.CreateObjectSpace(options: new SpoObjectSpaceOptions { Context = context }, dataLayer: "tenants");
```

- **The target.** The resolver returns a key (a short, stable text such as the tenant id) and how to reach the database:
  `FromProviderKey` or `FromFactory` (Frelis SPO makes the provider and releases it with the target) or `FromProvider` (a provider
  the application owns, for example over its own data source; never disposed by Frelis SPO). Frelis SPO never builds a connection
  string itself, and only the key ever appears in a message, log line or trace.
- **One activated layer per key.** The first use of a key activates its database: the schema check runs once per database, and the
  layer has its own statement cache. Two concurrent first uses activate once; a failed activation is not remembered, and a failing
  database for one key does not affect another.
- **Bounded.** At most `MaxResolvedLayers` keys (256 by default) are active. A new key evicts the least recently used one without an
  open ObjectSpace: its providers, in-memory database and pooled connections are closed. A key seen again is activated again. When
  every active key has an open ObjectSpace, a new key is refused with `SPO1174`, so dispose ObjectSpaces at the end of each unit of work.
- **The resolver is on the hot path.** It is called once per ObjectSpace. Keep it fast and free of database calls: cache your tenant
  catalog.
- **Migrations per key.** `factory.MigrateAsync("tenants", key)` migrates one database, `GetMigrationStatusAsync("tenants", key)`
  reads its state and `ActivateAsync("tenants", key)` checks it. The application loops over its own list of keys. `Activate()` and the
  hosting startup check leave resolved layers out, since their databases are not known at startup. A system ObjectSpace needs the key
  too: `CreateSystemObjectSpace(reason, "tenants", key)`.
- **Objects never cross layers.** An object of one tenant's ObjectSpace used with another tenant's ObjectSpace is `SPO1074`.
- **With or without tenant mode.** Without `UseTenantMode()` the database is the only wall: no tenant column, no extra predicate,
  and each database holds one tenant, which a wrong resolver answer breaks. With tenant mode the tenant column stays and the tenant
  filter is still in every statement: a row in the wrong database stays invisible to other tenants, at the cost of the extra column
  and key part. Security seams, company mode and everything else work per database as on a named layer.
- **Hosting.** `o.UseResolver(sp => ...)` makes a layer resolved; its scoped ObjectSpace is created with the scope's context
  (`UseScopeContext`), so the resolver sees the request's tenant.

Not here: a catalog of tenants, creating, deleting or moving tenant databases (the application's), and queries across tenant
databases.

## Hosts

- **Generic host** (`Frelis.SPO.Hosting`): `services.AddSpo(...)` registers the factory as a singleton, the default layer's
  `ISpoObjectSpace` as a scoped service, and each named layer's ObjectSpace under its name as a key
  (`[FromKeyedServices("archive")]`). A hosted service activates every non-resolved layer when the host starts, so a wrong or old schema makes
  `Host.StartAsync` throw. With an `ILoggerFactory` in the container, the trace writes to the logger `Frelis.SPO`. See
  [Configuration](configuration.md).
- **A plain service collection, no host**: the same `AddSpo` calls work. Nothing activates the layers for you, so call
  `ActivateAsync` at startup, or let each layer activate at its first database call.
- **No container** (desktop, mobile): create the factory with `SpoDataLayers.Create`, keep it for the life of the application,
  and dispose it at the end.
- **The browser** (WebAssembly): the browser cannot block a thread, so use the async calls only: `ActivateAsync`,
  `MigrateAsync`, `CommitChangesAsync` and the other `…Async` methods.

A scoped ObjectSpace never commits by itself: changes that are not committed by the end of the scope are discarded. It serves one
flow at a time, so parallel work creates its own ObjectSpaces from the factory.

Source: `DataLayerTests` and `ResolvedDataLayerTests` (conformance, on every provider), `SqliteResolvedLayerTests`,
`ModelDefinitionTests`, and the Hosting tests (`AddSpoTests`, `ScopedObjectSpaceTests`, `StartupCheckTests`, `ResolvedLayerScopeTests`).

## Batched inserts

A commit sends the new rows of one class in multi-row `INSERT … VALUES` statements instead of one statement and one round trip per row.

- **Statement sizes** (when `BatchSize` is above 1): a run of new rows is split into statements of 1, 2, 4, 8, 16, 32, 64 or 100 rows, largest first, so a run of 57 rows is four statements
  and the number of statement texts stays small. Every value is still a parameter. A statement never carries more rows than the provider's
  parameter limit allows for the table's columns (SQL Server: 2 098 parameters).
- **Size:** `SpoDataLayerOptions.BatchSize` is the most rows of one statement (default 100 on PostgreSQL and SQL Server and 1 on SQLite, where there is no round trip to save and a prepared row statement is faster; 1 writes row by row as before; below 1 is refused).
- **Order:** inside a commit, new rows of one class that do not depend on each other are written together; a row is still written after the rows it
  refers to. The rows, versions, numbers and audit entries are the same for every `BatchSize`.
- **Not batched:** audit rows, rows of a reference cycle, rows whose key the database generates and rows of a class with a legacy column are
  written one by one.
- **A failed statement** rolls the commit back as before. A key held by a soft-deleted row is still reported as such (`SPO1071`); the keys of the
  failed statement's rows are probed in row order after the rollback.

## Batched updates and deletes, and failures that name the row

On PostgreSQL and SQL Server a commit sends consecutive updates (also soft deletes and restores) of one class and one set of changed columns, and consecutive real deletes of rows nothing refers to,
as one command of single-row statements, with the number of rows each statement changed. A version conflict or a missing row therefore names its row at once, without a second run.
On PostgreSQL the whole batch is one statement (`UPDATE ... FROM unnest(...)` or `DELETE ... USING unnest(...)`, values as array parameters), so a batch costs one round trip whatever its row count; the rows the statement does not return are the conflicts or missing rows.
SQL Server keeps one statement per row in one command. SQLite runs its cached statement per row; the same `BatchSize` caps the statements of a batch.

- **A failed batch** (a constraint, or a value the database cannot store) is rolled back to a savepoint of its own and written again row by row; the row that fails raises the usual typed
  error, now with the object's key (`SpoConstraintViolationException.Key`, never a value or SQL).
- **Fail closed:** if every row succeeds when written alone, the commit is rolled back and raises `SpoBatchInconsistentException` (`SPO1290`); nothing is saved, the objects stay tracked and a counter is raised.
- **Not re-run:** a lost connection, deadlock, serialization failure or lock timeout is raised at once.
- Each batch of two or more rows costs a savepoint and its release in the same transaction. Inside a transaction block the commit's own savepoint still decides what is undone.
