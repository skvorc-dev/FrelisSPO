# Update scripts and seed data

<!-- spo-feature: update_scripts -->
Available since `0.1.0-alpha.5`. Current pre-release: `0.1.0-alpha.11`.

**Experimental.** The API may still change before the developer preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

A schema migration changes the structure. Sometimes the data has to change with it: fill a new column from an old one, split a
table's rows, or create the rows an application needs to start. A module declares that code next to its migrations, and the update runs
it in a fixed order, once per database.

## One update, in this order

For `SpoSchemaMode.Migrate` (`ApplyMigrations`, `Migrate` on the factory, or a data layer that opens in that mode):

1. Update scripts of phase `BeforeSchema`.
2. The schema migrations (unchanged: one transaction under the database lock).
3. Update scripts of phase `AfterSchema`.
4. Seeders.

Modules run in the order they were registered, so register a module after the modules it depends on. Inside a module and phase, scripts
run by `Order`, a number you choose, never a date. A module's scripts and seeders are listed by the module; nothing is found by scanning.

## An update script

```csharp
public sealed class FillDisplayNameScript : ISpoUpdateScript
{
    public string Id => "fill-display-name";          // a constant, forever
    public string Description => "Copies Name into DisplayName for old rows.";
    public int Order => 10;
    public SpoUpdatePhase Phase => SpoUpdatePhase.AfterSchema;

    public void Run(SpoUpdateContext context) =>
        context.ObjectSpace.ExecuteSql(
            "UPDATE \"Customer\" SET \"DisplayName\" = \"Name\" WHERE \"DisplayName\" IS NULL", new SpoSqlParameters());
}

public sealed class CustomersModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Customer.SpoMetadata];
    public IEnumerable<ISpoUpdateScript> UpdateScripts => [new FillDisplayNameScript()];
}
```

- **The id is a constant.** The id is stored with the run record and decides whether the script ran. An id that changes from start to start
  (`Guid.NewGuid()`, a clock) would run the script at every start, so the analyzer `SPO0124` refuses any `Id` that is not a literal, a
  `const` or a concatenation of constants. Never change an id after a release. An id is at most 100 characters and unique in its module.
- **Once per database.** A script runs in one transaction together with its run record. A script that throws rolls back its changes and
  its record, and the update fails with `SPO1360`: the message names the module and the script id, never a data value; the script's own
  exception is the inner exception. The next start tries the script again. A script that was recorded never runs again.
- **Before or after the migrations.** In `BeforeSchema` the database still has its old structure, so use raw SQL with the old names. In
  `AfterSchema` the structure matches the model and the ObjectSpace works as usual. `context.DatabaseVersion` is the module's stream version
  at that moment (a script can branch on it) and `context.VersionAtStart` the version when the update began. A run that failed after the
  migrations committed starts again at the new version, so `VersionAtStart` is then the new version: a script must not use it to decide
  whether its work is still needed (its run record already says so).
- **The ObjectSpace is a system ObjectSpace** of the script's transaction. Its changes commit with the record. Use the ObjectSpace or its
  raw SQL, which is a trust boundary: values are always parameters, never text you built.
- **A new database runs no scripts.** A database created by the update is built from the current model, so there is no old data to fix.
  Its scripts are recorded as skipped (outcome 2) so they never run there later; the seeders do run. The same goes for a module whose
  stream is new to an existing database.
- **A first start that was cut short stays a new database.** The records of a new database are written after the transaction that creates
  it. Until they are written, its install rows in the history are marked `unrecorded`; the next update, also by a newer release, records
  every script as skipped and runs none, and `RequireCurrent` fails with `SPO1364` until then.
- **Only the server runs scripts.** A client of a middle tier never does.

### What is not atomic

The whole update runs under an exclusive cross-instance update lock (file lock on SQLite, advisory lock on PostgreSQL, application lock
on SQL Server) so two application instances starting together never run a script or seeder twice; the second instance waits up to
30 seconds and sees the records written by the first; after that it stops with `SPO1057`, changes nothing and can be started again. SQLite removes the temporary `.lock` sidecar when it releases the update lock. Each script is atomic
with its record, and the migrations are atomic together. The whole update is
not: if a migration fails after a `BeforeSchema` script committed, that script stays recorded and the migrations roll back. If an
`AfterSchema` script fails, the new structure stays and `RequireCurrent` fails closed (`SPO1364`) until the script has run. A process
that ends during an update leaves the same states: the database engine undoes the open transaction, and the next update does what is
still pending.

## The run record

The table `<prefix>spo_update_script` has one row per script or seeder stamp and unit: `module`, `script_id`, `tenant_id` and `company_id`
(the empty Guid for none; the key), `description`, `phase` (1 before, 2 after, 3 seeder stamp), `script_order` (or the seeder's `Version`),
`applied_at` (UTC), `application_version`, `duration_ms` and `outcome` (1 applied, 2 skipped on a new database). It belongs to no entity
and no migration stream: the update creates it in a database that has tables, before the first script needs it. The application version
comes from `UseApplicationVersion` (or `SpoDataLayerOptions.ApplicationVersion`), else the entry assembly's version.

## Seeders

```csharp
public sealed class DefaultCountriesSeeder : ISpoSeeder
{
    public string Name => "default-countries";
    public int Version => 1;   // optional; default is 1

    public void Run(SpoUpdateContext context) =>
        context.ObjectSpace.FindOrCreate<Country>(c => c.Code == "HR", c => c.Code = "HR");
}
```

A seeder is idempotent "create if missing" code: it must change nothing when its data exists. Each seeder is stamped in
`<prefix>spo_update_script` by module, `Name`, `Version` and unit (`phase = 3`), so a new seeder or one whose `Version` was raised runs
at the next start even without a schema migration. It also runs after every update that applied anything (a migration, a script, or the
creation of the database), in a transaction of its own, with the system ObjectSpace. `FindOrCreate<T>(filter, init)` returns the matching
object or creates one and calls `init`.

## Tenants and companies

Frelis SPO keeps no catalog of your tenants or companies; you own it. In tenant mode or company mode a script (and a seeder) runs once for
each tenant or company, so tell the update which exist:

```csharp
builder.UseUpdateScopes(targetKey => [new SpoUpdateUnit(tenantA), new SpoUpdateUnit(tenantB)]);   // tenant mode
builder.UseUpdateScopes(targetKey => [new SpoUpdateUnit(null, companyA)]);                        // company mode
```

`targetKey` is the key of a database resolved at run time (a database per tenant), or null. A model in tenant or company mode with scripts
or seeders and no scope source fails closed (`SPO1363`); a unit that does not fit the mode is `SPO1366`. With a database per tenant each
database is its own update.

When a new tenant or company is created after the last update, call `RunPendingUpdatesAsync(unit)` (or `RunPendingUpdates(unit)`) on the
model or `ISpoObjectSpaceFactory`: it acquires the update lock, records `BeforeSchema` scripts as skipped for that unit, and runs pending
`AfterSchema` scripts and seeders for that unit alone.

## Look before you run

`GetMigrationStatus` lists the scripts that have not run in `PendingUpdateScripts`, in the order they would run, without running or
creating anything (a database without the record table has every script pending). `RequireCurrent` fails with `SPO1364` while any
is pending. For a debugging session, `SpoModelBuilder.RunUpdateScripts(false)` or `SpoDataLayerOptions.RunUpdateScripts = false` skips scripts
and seeders in `Migrate`: the migrations still run and nothing is recorded, so the scripts are still pending afterwards.

## Codes

| Code | When |
|------|------|
| `SPO0124` | analyzer: the id of an update script is not a constant |
| `SPO1360` | a script failed and was rolled back |
| `SPO1361` | a seeder failed and was rolled back |
| `SPO1362` | an invalid script: empty or too long id, a duplicate id, or two scripts with one order in a phase |
| `SPO1363` | tenant or company mode with scripts and no scope source |
| `SPO1364` | scripts are pending and the schema mode does not run them |
| `SPO1365` | the provider cannot keep a script and its record in one transaction |
| `SPO1366` | the scope source returned a unit that does not fit the mode |

Source: `UpdateScriptTests` (Tests.Conformance, on SQLite, PostgreSQL and SQL Server), `AppUpdateLifecycleTests` and
`AppUpdateInterruptionTests` (Tests.SQLite), `UpdateScriptPlanTests` (Tests.Unit) and `UpdateScriptIdAnalyzerTests` (Tests.Generators).
