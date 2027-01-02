# Migrations

<!-- spo-feature: schema_migrations -->
Available since `0.1.0-alpha.1`. Current pre-release: `0.1.0-alpha.11`.

This page covers a first walk on SQLite, how to scaffold the next migration from the model, two checks an application runs in its own tests, and how a stream
declares its oldest supported version. The
migrations themselves, the runner and the upgrade rules are in the [design note](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/architecture/migrations.md).

**Experimental.** The API may still change before the developer preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

An application that ships on a SQLite file has an update flow of its own, with a backup before the migrate step: see [Shipping an application on SQLite](shipping-sqlite-apps.md).

## From an empty database to version 2

This walk uses SQLite and one console project. Set up the package feed as in [First steps](first-steps.md#start-with-a-template), then create the project:

```bash
dotnet new console -n Shop -f net10.0
cd Shop
dotnet add package Frelis.SPO.Core --version 0.1.0-alpha.11
dotnet add package Frelis.SPO.Provider.SQLite --version 0.1.0-alpha.11
```

### 1. The class

Save this as `Model.cs`:

```csharp
using System.Collections.Generic;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

[SpoEntity("8d0f3a52-6c1e-4b7a-9a44-2f5e1c7b9d03")]
public partial class Customer : SPOBaseObject
{
    [SpoField(1)]
    public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class ShopModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Customer.SpoMetadata];
}
```

### 2. The program

Replace `Program.cs`. It scaffolds, applies, exports the script or only prints the status, depending on the argument.

```csharp
using System;
using System.Globalization;
using System.IO;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;

var definition = new SpoModelBuilder()
    .AddModule<ShopModule>()
    .UseSchemaMode(SpoSchemaMode.RequireCurrent)
    .Define();

if (args is ["scaffold", var version, var name, .. var rest])
{
    var number = long.Parse(version, CultureInfo.InvariantCulture);
    var previous = rest is [var snapshotFile] ? File.ReadAllText(snapshotFile) : null;
    var result = SpoMigrationScaffolder.Scaffold(definition, new SqliteProvider(), previous,
        new SpoMigrationScaffoldOptions { Version = number, Name = name, ClassName = $"M{number:D4}_{name}", Namespace = "Shop.Migrations" });
    foreach (var refusal in result.Refused)
        Console.WriteLine(refusal.Message);
    foreach (var path in result.WriteFiles("Migrations"))
        Console.WriteLine(path);
    return;
}

await using var factory = SpoDataLayers.Create(d => d.Default(definition, o => o.UseSqlite("Data Source=shop.db")));

if (args is ["migrate"])
    await factory.MigrateAsync();

if (args is ["script"])
{
    var script = await factory.GenerateMigrationScriptAsync();
    await File.WriteAllTextAsync("pending.sql", script.Sql);
}

var status = await factory.GetMigrationStatusAsync();
Console.WriteLine(status.State);
foreach (var stream in status.Streams)
    Console.WriteLine($"  stream {stream.Stream}: at {stream.CurrentVersion?.ToString() ?? "-"}, latest {stream.LatestVersion}, pending {stream.PendingCount}");
```

The application uses `RequireCurrent`: it does not open a database that is behind. Only `migrate` changes the schema.

### 3. Scaffold and register the first migration

```bash
dotnet run -- scaffold 1 Initial
```

This writes `M0001_Initial.cs`, `.sql` and `.snapshot.json` into `Migrations`. Commit all three. The source generator now lists the
migration classes of the assembly `Shop` in `Frelis.SPO.Generated.ShopMigrations.All`. Register the list in `Program.cs`:

```csharp
var definition = new SpoModelBuilder()
    .AddModule<ShopModule>()
    .UseSchemaMode(SpoSchemaMode.RequireCurrent)
    .UseMigrations(Frelis.SPO.Generated.ShopMigrations.All)
    .Define();
```

### 4. Apply it and check

```bash
dotnet run              # Empty:   stream app: at -, latest 1, pending 0
dotnet run -- migrate   # Current: stream app: at 1, latest 1, pending 0
```

### 5. Change the class

Add two properties to `Customer`, one not nullable and one nullable:

```csharp
[SpoField(2)]
public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }

[SpoField(3)]
public string? Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); }
```

`dotnet run` now prints `ModelAhead`: the model has changes that no migration holds.

### 6. Scaffold version 2

Pass the snapshot of the last migration:

```bash
dotnet run -- scaffold 2 AddRankAndEmail Migrations/M0001_Initial.snapshot.json
```

The project does not compile until you edit `Migrations/M0002_AddRankAndEmail.cs`: replace `FILL_IN_DEFAULT_VALUE` with the value
that the existing rows get. `DefaultValue` takes a C# value of the column's type, here an `int`, not SQL text:

```csharp
m.AddColumn("Customer", new SpoMigrationColumn("Rank", SpoStorageType.Int32, false) { DefaultValue = 0 });
```

The `.sql` file beside the class is a preview from the time of scaffolding. It is not updated when you edit the `.cs` file, so
do not run it. Export the script that runs, after the edit:

```bash
dotnet run -- script    # writes pending.sql, changes nothing
```

### 7. Apply version 2 and check

```bash
dotnet run              # Pending: stream app: at 1, latest 2, pending 1
dotnet run -- migrate   # Current: stream app: at 2, latest 2, pending 0
```

## Adopt an existing database

Keep `CheckOnly` for day-to-day mapping checks if another application's deployment still owns the schema. To give
Frelis SPO responsibility for later migrations, register the snapshot of the schema that already exists as a
baseline. Check it against a representative database first.

`SpoBaselineRegistration` and `SpoMigrationState` are in `Frelis.SPO.Abstractions.Migrations`, `SpoSchemaMode` in
`Frelis.SPO.Abstractions.Schema`, `SpoMigrationScaffolder` in `Frelis.SPO.Core.Migrations`, and `SpoMigrationVerifier` in
`Frelis.SPO.Core.Model`.

For a legacy marker or lock-counter model, use the additive audit migration script to bring an older table to
the baseline shape if it needs the nullable audit columns. The older writer can omit them. Export the snapshot
after the model and the installed structure agree, then keep it with the migrations.

```csharp
var model = new SpoModelBuilder()
    .AddModule<AppModule>()
    .UseSchemaMode(SpoSchemaMode.Migrate)
    .UseBaseline(new SpoBaselineRegistration("app", 1, "ExistingSchema", baselineSnapshot))
    .Build(provider);

model.Adopt(connectionString);
```

The version and stream identify the installed baseline. Adoption checks the declared structure and writes the
history records for matching streams. Retain the committed snapshot for when you scaffold the first change after
that baseline. [Mapping and running alongside an older client](existing-databases.md#move-an-application-while-the-older-client-keeps-running)

## Export a pending migration script

Available since `0.1.0-alpha.7`.

An administrator can generate SQL for a default or named SQLite, PostgreSQL, or SQL Server data layer. The factory
reads the schema and migration history without activating the data layer or applying changes.

```csharp
// The default data layer: factory.GenerateMigrationScriptAsync()
var script = await factory.GenerateMigrationScriptAsync(dataLayer: "billing", cancellationToken);
if (script.IsEmpty)
    Console.WriteLine("The database is current.");
else
    await File.WriteAllTextAsync("pending.sql", script.Sql, cancellationToken);
```

For a resolved layer, pass the key that its resolver uses to select the database. This example uses `tenant-a` on the `billing` layer.

```csharp
const string targetKey = "tenant-a";
var tenantScript = await factory.GenerateMigrationScriptAsync("billing", targetKey, cancellationToken);
```

The synchronous form for a resolved target is `GenerateMigrationScript("billing", targetKey)`.
Pass `null` as the layer name to select a resolved default layer.

The synchronous form is `GenerateMigrationScript()`. Review the SQL and run it against the same database state it was
generated from. Use a single session for the script. Generate a new script after another administrator changes the schema
or applies migrations. A fresh database gets the schema and initial history stamp that `Migrate` would create. An upgrade
includes per-migration stream, version and checksum comments and the history writes.

A pending `ISpoUpdateScript` or `ISpoSeeder` can also implement `ISpoScriptableStep.GetScriptSql` and return trusted SQL
for that provider. The script runs the SQL in that step's transaction and writes the corresponding update record.
Returning null leaves that provider undeclared. The factory raises `SpoMigrationScriptException` (`SPO1646`) with every
pending step without a declaration. Each configured update scope uses the declared SQL for its scheduled invocation.
The application authors the SQL to have the same effect as the C# step and leaves transaction control to the script.
`GetScriptSql` receives only the provider name, and the SQL is asked for once per step. The generator reuses that same text for every
configured update scope, so exported script SQL gets no tenant or company scope and cannot differ per scope. When the effect of a step
depends on the tenant or company it runs for, return null from `GetScriptSql` and apply the step with `Migrate`, which runs the C# step in
each scope.
A rebuild or mode switch that needs a catalog changed by an earlier pending operation also raises `SPO1646`
with the migration name. Run `Migrate`, or script in two passes using the intermediate model for the first pass.
Run the script in a client configured to stop at the first SQL error. For catalog inspection and
scaffolding, see the [tooling guide](tooling.md#scaffold-source-from-an-existing-database).

## Scaffold the next migration

`SpoMigrationScaffolder` compares the model with the snapshot you committed with the last migration and writes the next one: a C#
class in the authoring form, the SQL script of the same steps for your provider, and the new snapshot. Nothing runs: an administrator
reviews the script, you commit the class and the snapshot, and `Migrate` applies it.
`WriteFiles` creates the output directory when it has files to write. A temporary `.spo-scaffold-*` folder may remain if cleanup fails.
A completed write still returns the published paths. A failed write still reports its original error.

```csharp
var previous = File.Exists("Migrations/M0001_Initial.snapshot.json") ? File.ReadAllText("Migrations/M0001_Initial.snapshot.json") : null;
var result = SpoMigrationScaffolder.Scaffold(definition, provider, previous,
    new SpoMigrationScaffoldOptions { Version = 2, Name = "AddRank", ClassName = "M0002_AddRank", Namespace = "MyApp.Migrations" });
foreach (var refusal in result.Refused)
    Console.WriteLine(refusal.Message);
result.WriteFiles("Migrations");   // M0002_AddRank.cs, .sql and .snapshot.json: all three or none
```

- Classes and properties are matched by their ID and field number, so a changed table or column name is a rename. Covered: a new or
  removed class, a new or removed property, a rename, a longer or removed `[SpoMaxLength]`, a property that starts to accept null (not
  on SQLite, `SPO1141`), and new, removed or changed indexes.
- A change that would lose data or that the provider cannot run, such as a type change or a shorter length, is in `Refused` with the
  class and property; `WriteFiles` then writes nothing and throws `SPO1142`. Write that step by hand.
- A dropped table or column is scaffolded, but the class has `AllowDataLoss = true` commented out: the migration does not run until
  you decide.
- Before you remove a class of a hierarchy, delete its rows or convert them to a class that stays. The scaffold marks `LosesData` for
  the columns it drops, but it does not touch the rows of the removed class that are in the root's table: a query of the root that
  meets such a row fails with `SPO1188`.
- A new property that is not nullable needs a value for the rows that are there: the class says `FILL_IN_DEFAULT_VALUE`, which does
  not compile until you write one.
- The first snapshot: pass `null` for a database that has no tables, or export it once with `model.ExportSchemaSnapshot()`, a method of the model that `Build(provider)` returns.
  A snapshot that cannot be read, or that holds a name that is not a valid identifier, is refused with `SPO1143`.

After you save the generated migration class, the source generator creates a list in `Frelis.SPO.Generated`. In an assembly named `MyApp`, pass `Frelis.SPO.Generated.MyAppMigrations.All` to `SpoModelBuilder.UseMigrations`. The generated list is internal to the assembly containing the migration classes. If that assembly is separate, expose the list through a property or a module in that assembly. Apply the registered migrations in your deployment step with `factory.MigrateAsync()`.

## Declared column defaults

**Experimental.** A stored scalar field can declare the database default used by a fresh schema and by scaffolded migrations. Supply
one expression for each provider your application uses. Model activation refuses a missing or invalid expression
with `SPO1510`.

```csharp
[SpoField(1), SpoColumnDefault(Sqlite = "40 + 2", PostgreSql = "42", SqlServer = "42")]
public int Score { get => field; set => SetPropertyValue(nameof(Score), ref field, value); }
```

The expression is trusted application code and is emitted in DDL. Keep it independent of user input. Use one scalar
expression without statement separators, comments, line breaks or unbalanced quoting or parentheses. The database
parses the expression when it runs the DDL. Choose an expression whose result fits the column's storage type.
Review the expression when acknowledging the
`SPO0199` analyzer warning. Projects that treat warnings as errors can acknowledge a reviewed declaration with a scoped `#pragma warning disable SPO0199`.

A database default applies to inserts that omit the column. ObjectSpace uses the value supplied by an ordinary
property. Use [`[SpoDatabaseValue]`](existing-databases.md#columns-filled-by-the-database) on SQLite or PostgreSQL to omit
the column on insert and read the value back. For example, the following property receives the database's value after
commit.

```csharp
private int score;

[SpoField(1), SpoDatabaseValue(SpoDatabaseValueOn.Insert)]
[SpoColumnDefault(Sqlite = "40 + 2", PostgreSql = "42")]
public int Score => GetPropertyValue(nameof(Score), ref score);
```

Changing or removing a declared default changes future inserts. Existing values are preserved. When adding a field
with a default, the migration also uses it for the existing rows. SQLite adds or changes an expression default on an
existing table through the generated migration class, which reads the catalog and rebuilds supported tables. Its SQL
preview describes the rebuild. SQLite refuses layouts it cannot preserve, including tables with triggers. SQL Server looks up the column's current default constraint before removing or replacing it.

`CheckOnly` reports a catalog mismatch as a warning with the table and column name. It leaves the database default
unchanged.

## Generated-key migrations

<!-- spo-feature: generated_key_migrations -->
Available since `0.1.0-alpha.7`.

A migration scaffold for `[SpoDatabaseKey]` writes SQLite's `INTEGER PRIMARY KEY AUTOINCREMENT`,
PostgreSQL's `GENERATED BY DEFAULT AS IDENTITY`, or SQL Server's `IDENTITY(1,1)`.
Confirm the model with `CheckOnly` after applying the migration.

`ChangeGeneratedKey` preserves existing key values on supported SQLite layouts and PostgreSQL identity
columns. SQLite rebuilds the table and keeps indexes and foreign references. Its company ownership
switch also keeps the autoincrement high-water mark, including values from deleted rows.
PostgreSQL initializes the new identity above the largest stored positive key. SQL Server changes to
an existing identity are refused by the scaffolder as a key change, because changing the property
requires an application migration. [SQLite allocation](https://www.sqlite.org/autoinc.html) and
[PostgreSQL identity operations](https://www.postgresql.org/docs/current/sql-altertable.html)
describe the database behaviors.

SQLite refuses database-generated keys in tenant mode (SPO1492).

## Check that the migrations build the model

A new database is created from the model, but an upgrade builds the same schema from the migrations. The check that the two agree is
a test: replay every migration on an empty database, then compare the result with the model.

```csharp
var model = new SpoModelBuilder().AddModule<CustomerModule>().UseMigrations(migrations).Build(provider);
SpoMigrationVerifier.ReplayMatchesModel(model, emptyDatabaseConnectionString);
```

- Pass a connection string to an **empty** database. A provider that owns its connection source (PostgreSQL) takes `null`.
- It throws `SpoSchemaMismatchException` (SPO1004) listing **every** difference: the table, the column and the kind. The database is
  rolled back, so it is empty again.
- The replay uses the same structural checks as `CheckOnly`, including column types, nullability, primary keys and indexes. With tenant or company mode it also checks the shape of the model’s foreign keys. A PostgreSQL foreign key can be deferrable and still match that shape.
- Run it on every provider the application targets, in CI, for each release.
- A stream with a squash point cannot be replayed from empty, because its earlier migrations are not in the model. The helper refuses
  it with `InvalidOperationException`.

## Audit guard upgrades

On PostgreSQL and SQL Server, an upgrade reconciles the guard triggers on the audit tables in the migration transaction. This also applies when the version history is current and the existing catalog needs a guard from a newer release. SQL Server rebuilds a guard to match the audit table's current columns. A reviewed migration script includes guard repairs for the existing database it inspected. `CreateOrCheck` can bring the guards up to date at activation. Run `CheckOnly` to inspect the catalog without applying the repairs. A guard mismatch is reported as `SPO1004` with `AuditGuardMissing` in `Differences`.

`RequireCurrent` normally checks the migration history. Run `CheckOnly` to inspect the installed guards separately. When an adopted database needs a structural check to bind its existing columns, `RequireCurrent` also checks the guards without changing them.

Before starting an upgraded application with a restricted runtime role, run `Migrate` or apply its reviewed migration script using the schema owner. This installs the PostgreSQL truncate guard on databases created by `0.1.0-alpha.8`. If the runtime role opens with `CreateOrCheck` and the database refuses the repair, the same mismatch includes the database error as `InnerException`.

## Index, length and number changes

The replay check compares indexes too: every index of the model by name, columns, uniqueness and condition (`MissingIndex`,
`IndexDiffers`). The operations a migration uses:

- `CreateIndex` and `CreateUniqueIndex`, with a `SchemaIndexCondition` for an index over some of the rows, and `DropIndex`.
  A unique index over rows that hold the same values twice fails with `SPO1126`, which names the index; nothing is changed.
- `ChangeMaxLength(table, column, previousMaxLength)` for a changed `[SpoMaxLength]`. Narrowing can lose data, so the migration needs
  `AllowDataLoss`, and it fails with nothing changed when a stored text is longer.
- `ResetSequence(entityId, fieldNumber)` when the series of a `[SpoSequential]` property changes or the attribute goes.

See [Indexes and string lengths](indexes.md) and [Sequential numbers](sequential-numbers.md#migrations).

## Modules and tenant mode

Experimental. A module scaffolds its migrations in its own stream without knowing whether an application turns
tenant mode on. In a model with `UseTenantMode()`, Frelis SPO gives them the tenant shape when it plans them: a created table gets
the tenant column first, its keys, foreign keys and indexes lead with it, and an index named by the convention gets the tenant
name (a later `DropIndex` of it follows). The checksum is the module's own, so the same migration is valid in both modes.

When the application turns tenant mode on in one of its own migrations (`EnableTenantMode`), that switch converts the module
tables too: on a database below the switch the module's pending migrations run as written, and the switch converts their
tables; on a database past it they run in the tenant shape. A replay from an empty database gives the same result as a fresh
create.

A module stream cannot be lifted, and is refused in tenant mode with `SPO1148`, when it holds raw SQL, a tenant or company switch,
or a baseline.

## Module streams in company mode

Experimental. Company ownership is declared on a module's classes, so a module scaffolds its migrations with
`UseCompanyMode()` and they carry the company shape: the hidden company column, the unique key with it and the composite
foreign keys. Without tenant mode they run as written; with tenant mode Frelis SPO puts the tenant column in front, as above.
Scaffold a module without tenant mode in both cases.

- Streams run in module registration order; say what a migration needs from another stream with its `after` value.
- All pending migrations of all streams run under one lock in one transaction. The result is checked against the whole model, so a
  migration that left out the company column or a composite foreign key commits nothing.
- A module stream needs no migration in the application's stream: an upgrade that applied migrations and passed that check
  records the new model with the application's stream, so `RequireCurrent` and the migration status see the database as current.
  A model that changed without any migration stays refused.
- Still refused: a baseline of a module's stream (`SPO1159`), a company switch in a module's migration (`SPO1159`), and, with
  tenant mode as well, an application migration that turns tenant mode on beside module migrations (`SPO1148`).

## File tables

The tables of [files and images](files.md) migrate in the module stream `frelis-spo.files`, a stored name that does not change. Switching soft delete of a file type
off is refused while soft-deleted rows exist (`SPO1600`), and registering the first database file store adds its content tables.

## Switching tenant mode and company mode

`SpoMigrationScaffolder` scaffolds mode switches for existing databases that already hold rows (on SQLite by table rebuild, on
PostgreSQL and SQL Server by `ALTER TABLE`):

- **Tenant mode (`EnableTenantMode` / `DisableTenantMode`):** enabling writes `#error` until you supply `existingRowsTenant`
  (`Guid.Empty` is refused) and checks `spo_sequence.series_key` against the tenant limit (`SPO1150`). Disabling requires
  `AllowDataLoss = true` and fails if any table holds more than one tenant (`SPO1151`).
- **Company mode (`MarkCompanyOwned` / `UnmarkCompanyOwned`, `EnableCompanyMode` / `DisableCompanyMode`):** marking writes `#error`
  until you supply `existingRowsCompany`, rebuilds keys/foreign keys/indexes in the company shape, and moves counter rows to that
  company. Unmarking and `DisableCompanyMode` require `AllowDataLoss = true`: unmarking merges each counter series at its highest
  `next_value` and fails as `SPO1152` if two companies collide on a unique index; `DisableCompanyMode` fails as `SPO1152` while any
  counter still belongs to a company. See [Tenant mode](tenant-mode.md) and [Company mode](company-mode.md).

## Features that go away

When a model no longer has a class with a [sequential number](sequential-numbers.md), or no longer serves the [middle tier](middle-tier.md), the database keeps the counter table or the request log with its rows, and the application opens it as before. A later version of those built-in streams than the application knows is still refused with `SPO1043`.

Four features are different, because their tables must stay guarded: the [audit trail](audit.md), read auditing, [personal data](personal-data.md) protection, and the encryption keys (also tenant keys). When the database has their tables and the model has the feature turned off, `Migrate` and `RequireCurrent` fail with `SPO1648`, which names the feature, and nothing is opened, not even for reading. `GetMigrationStatus` reports such a database as `FeatureOff` (not `Newer`: the application is not older than the database). Turn the feature on again. `CreateOrCheck` and `CheckOnly` do not read the migration history, so they do not make this check: use `Migrate` or `RequireCurrent` for a database with these tables.

## Squash point

A stream can declare the oldest version it still supports. Migrations below it are then not applied, and a database older than it
cannot be upgraded:

```csharp
new SpoModelBuilder().UseSquashPoint("app", 5);
```

A database whose stream is below the squash point fails with `SPO1066` in `Migrate`, `RequireCurrent`, adoption and
`GetMigrationStatus`, and nothing is written. Install a release that reaches version 5 first, then upgrade. The version must not be
above the stream's latest migration; the model refuses to build otherwise.

Source: `MigrationReplayTests` and `MigrationScaffoldTests`, which run on SQLite and PostgreSQL.

## Data changes

Code that fixes or seeds data runs beside the migrations, once per database and in a fixed order: see [Update scripts and seed data](update-scripts.md).

## Hierarchies and value types

Scaffolding handles an [inheritance hierarchy](inheritance.md): the first derived class of a root with rows adds the `spo_type` column with the root's entity id as the default of the existing rows, and the columns or own table of a derived class belong to that class's migration stream. A [complex value type](value-types.md) member column is named in the snapshot by the owner's and the member's field number, so renaming the property, the member or the value type is a column rename, and a new member adds a column to every table that holds the value type. Switching a class between `ParentTable` and `OwnTable` on an existing database has no migration yet.

[Views](views.md) participate in snapshots and scaffolding via a canonical definition hash (invariant across CLR/property renames). `CreateView` and `DropView` carry no data loss: removed or changed views — and views transitively depending on a structurally altered table — are dropped in reverse dependency order before table operations and recreated in dependency order after. A view reading an entity or view from another migration stream requires declaring that stream on `ISpoModule.DependsOnStreams` (`SPO1392`).

In a hand-written `CreateView(view, selectSql)` migration, use `{prefix}` at the start of a table or view identifier in the `SELECT` (for example, `"{prefix}Customer"` on SQLite or PostgreSQL, or `[{prefix}Customer]` on SQL Server). The renderer substitutes the application's table prefix, or an empty string if none is configured. Leave the token out for names that do not receive the application prefix. The token remains in the migration and its checksum; existing migrations without the token are unchanged.
