# Samples

If you add a `spo-ids.json` registry when adapting a sample, start with `SpoIdRegistry=Warn` while recording the entities
and fields you keep. **Synchronize registry** records sample declarations. Use **Assign the next free field number**
for new fields or copied fields that clash, and set `SpoIdRegistry=Enforce` once the registry matches the model.

When adding a sample entity in a Roslyn IDE, use **Assign a new entity ID** if its `[SpoEntity]` declaration is missing an ID.
**Use SetPropertyValue in this setter** gives simple `[SpoField]` properties the tracked setter used by the samples.
For a new mapped reference, `SPO0052` suggests the `[SpoField(n)]` attribute to add. The field-number action can add it without changing `[SpoAssociation]`.

> **Current alpha API.** The samples follow `main`; the API is still alpha and may change.


## Override one German error message

Available since `0.1.0-alpha.7`.

Register the translation at application startup. When the current UI culture is German, this replaces the lock timeout text.
Other messages continue to use the bundled German resources. Use the runtime message key contract for overrides; error-code catalog descriptions with no runtime message are refused.

```csharp
using System.Globalization;
using Frelis.SPO.Abstractions.Localization;

SpoLocalization.RegisterCulture(CultureInfo.GetCultureInfo("de"), new Dictionary<string, string>
{
    ["AbstractionsMessages.LockTimeout"] = "Die Sperre für diesen Vorgang wurde nicht rechtzeitig freigegeben.",
});
```

[Runtime message translation guide](../site/error-handling.md#runtime-message-translations)
## Preview orphan file rows

This maintenance sample uses a system ObjectSpace. The default call reports eligible rows without changing them.

```csharp
await using var space = factory.CreateSystemObjectSpace("preview orphan file rows");
var preview = await space.Files.PurgeOrphanFileRowsAsync(maxKeys: 50);
Console.WriteLine($"{preview.Count} file rows eligible for purge");
```

For a tenant model, create the system ObjectSpace with that tenant's scope. [File maintenance guide](../site/files.md#purge-orphan-file-rows)
## Recover from an interrupted save

When adapting a sample to a data-layer factory, keep the same ObjectSpace after a standalone save returns
`SPO1260`. After the database is reachable again, call `CommitChangesAsync(cancellationToken)` on that
space to save its pending changes. With `SPO1014`, open a fresh ObjectSpace and look up the affected keys
before deciding whether to save again. [Retry and recovery guide](../site/resilience.md)

## Headless smoke check

Run the sample smoke from the repository root. The validator checks that its inventory includes every sample project, and this command builds and runs the sample applications and checks their output. The shared libraries build through their consumers.

```bash
python3 scripts/validate_repository.py --sample-smoke
```

The full run uses SQLite, loopback servers, .NET 10 with the `wasm-tools` and `android` workloads, Node.js 22 or later, Chrome or Chromium, and an Android SDK with the command-line tools, an emulator, and the API 36 default x86-64 system image. Set `CHROME`, `ANDROID_HOME`, or `SPO_ANDROID_SYSTEM_IMAGE` to select an installed alternative. The Android check boots a disposable virtual device without a window. The runner prints the path to its logs. The two WebAssembly projects keep separate Debug and Release lock files because Debug includes the SDK’s Hot Reload package.

- Use `--managed-only` after `--sample-smoke` on a machine without the platform workloads. This runs the console, migration, onboarding and scaffolding samples, and the middle-tier server and console client.
- The provider gate can add `--provider-gate` to run the PostgreSQL paths. Pass its usual `FRANKENSPO_PG` for the console sample, which creates and cleans up its own schemas. The migration sample needs a separate empty disposable database in `FRANKENSPO_SAMPLE_MIGRATE_PG`. The samples do not expose a SQL Server mode. The normal smoke run uses no live PostgreSQL or SQL Server connection.

## SpoExample

Projects that show Frelis SPO's main features end to end on SQLite and PostgreSQL:

- `SpoExample.Module` (class library): the shared model assembly of the console, migration, middle-tier and platform examples, with `SampleModule : ISpoModule`
  that lists all business objects. `Customer : SPOBaseObject` has a string, a decimal, an enum and a nullable UTC `DateTime`;
  `Order : SPOBaseObject` refers to a customer (`[SpoAssociation]` on the reference, which is the stored field, with a
  `[SpoKeyOf]` key property next to it), and `Customer.Orders` is the matching collection. The middle-tier sample's
  `Product`, `SalesOrder` and `InternalNote` and the platform sample's `PlatformTicket` are in it too. Every scalar property
  is written by hand with a backing field and `SetPropertyValue(nameof(X), ref x, value)`; `Product.Price` shows the style
  without a backing field (`GetPropertyValue` and `SetPropertyValue`). `Order.Customer` is a reference with a backing field
  (filled when the order loads) and `Customer.Orders` a collection written with `GetCollection`. The source generator is referenced as an analyzer.
  A [complex value](../site/value-types.md) such as an address uses the same field-backed call as a scalar. For example,
  `set => SetPropertyValue(nameof(ShipTo), ref field, value);` tracks each mapped member of `ShipTo`.
- `SpoExample.Console`: builds the model with `SqliteProvider` (or `PostgreSqlProvider` when a connection string is passed
  as an argument), opens an ObjectSpace, adds a customer and saves, reads it back in a new ObjectSpace, updates it and
  reads it again. It then adds three customers, queries the Gold customers with `Where`, `OrderBy` and `Take`,
  soft-deletes one, and shows it hidden and visible again with `IncludeDeleted()`. It then shows `First`, `Count` and a
  projection into a record (`Select`), three orders, then the associations: one order loaded with its customer
  (`Include`, which loads ahead what first access would load anyway), a customer's orders loaded with `Load`, and a `Join` on the key into a record. It then shows a
  `CommitChanges` that fails and is rolled back, and a second model that maps a table written by hand in snake_case and
  only checks it (`CheckOnly`).
  On SQLite, it creates and deletes two temporary files; on PostgreSQL, it creates and drops two temporary schemas.
  It exits with 0.

Run it from the repository root:

```bash
# On SQLite (default):
dotnet run --project samples/SpoExample.Console

# On PostgreSQL (pass connection string from your environment):
dotnet run --project samples/SpoExample.Console -- "<PostgreSQL connection string>"
```

The PostgreSQL connection string comes from the reader's own environment. The console sample uses its own Npgsql data source.
For a long-running application, share a pooled data source across requests and configure automatic preparation as shown in the
[PostgreSQL guide](../site/postgresql.md#automatic-statement-preparation).

Sample output on SQLite (English; the sample's own text, not library messages, except the rollback's error message). The ID
and times differ on each run:

```text
Added    01a1afc9-4eac-7463-a491-93f91cc42842 Ada Lovelace, tier Standard, credit 1250.75
Read     01a1afc9-4eac-7463-a491-93f91cc42842 Ada Lovelace, tier Standard, credit 1250.75, last order 2026-11-03T07:36:08.1041910Z
Updated  01a1afc9-4eac-7463-a491-93f91cc42842 Ada Lovelace, tier Gold, credit 1350.75
Checked  01a1afc9-4eac-7463-a491-93f91cc42842 Ada Lovelace, tier Gold, credit 1350.75
Added    three more customers
Query    first two Gold customers by name: Ada Lovelace, Edsger Dijkstra
Deleted  Edsger Dijkstra (soft delete: the row stays)
Hidden   first two Gold customers after the delete: Ada Lovelace, Grace Hopper
Visible  first two Gold customers with IncludeDeleted(): Ada Lovelace, Edsger Dijkstra (deleted)
Names    Ada Lovelace, Alan Turing, Grace Hopper
First    Ada Lovelace, the first Gold customer by name
Count    3 customers, soft-deleted ones left out
Lines    Ada Lovelace 1350.75; Alan Turing 300; Grace Hopper 500
Added    three orders, two for Ada and one for Grace
Include  order 3 belongs to Grace Hopper
Load     Ada Lovelace has orders 1, 2
Join     Ada Lovelace #1 40; Ada Lovelace #2 25.50; Grace Hopper #3 99.99
Rollback CommitChanges failed: Column 'LastOrderAt' of table 'Customer' got a DateTime that is not UTC. Convert it to UTC before saving; nothing was written.
Rollback 3 customers before, 3 after: nothing was written
Legacy   Margaret Hamilton, tier Gold, in the snake_case table (CheckOnly)
```

### Aliases over the orders collection

In a model that registers both `Customer` and `Order`, add these properties to `Customer`:

```csharp
[SpoAlias] public int OrderCount => Orders.Count;
[SpoAlias] public int OrderNumberTotal => Orders.Sum(order => order.Number);
```

With the orders committed, project the aliases and sort by the count on the database:

```csharp
var activity = space.Query<Customer>()
    .Where(customer => customer.OrderCount > 0)
    .OrderByDescending(customer => customer.OrderCount)
    .Select(customer => new { customer.Name, customer.OrderCount, customer.OrderNumberTotal })
    .ToList();
```

Use the full model for this example. The legacy `CheckOnly` example binds a separate model over a single customer table.

### Clone an owner with a file property

With file storage configured and a tracked object whose `Photo` is a `SpoImage` property, clone it and commit the independent image copy with its new owner.

```csharp
var copy = await space.CloneAsync(card, cancellationToken: cancellationToken);
await space.CommitChangesAsync(cancellationToken);
using var photo = await copy.Photo!.OpenReadAsync(cancellationToken);
```

[Clone guide](../site/clone.md)

### Copy a protected file to another owner

Both properties in this example are marked `[SpoGdpr]`. The source ObjectSpace can read the original and the target
ObjectSpace tracks the new owner.

```csharp
target.Passport = await source.Passport.CopyAsync(targetSpace, cancellationToken);
await targetSpace.CommitChangesAsync(cancellationToken);
```

The target commit protects the copy's name and content with the target subject's key. If the owner reaches the subject
through an intermediate record, such as a shipment through its order, the commit uses the order's current saved reference
unless it changes that reference in the same commit. [Files and images](../site/files.md#encrypted-content)

### Security-field declarations

Application entities deriving from built-in `SpoUser` inherit the internal stamp's export and audit exclusions. Persistent security fields with secret names, and fields explicitly marked `[SpoSecret]`, are checked at build time. Exclusions on a complex value property apply to all its stored member columns. See [Secret-field exclusions](../site/security.md#secret-field-exclusions) for the annotation requirements and reviewed exemptions.

### What it does not show yet

- Hard delete of an `SPOBaseObject` entity. `Delete` on this entity is a soft delete. The real `DELETE` of an `SPOLiteObject<TKey>` entity is not shown.
- Concurrency and version checks (a save that finds the row changed by someone else).
- An uncertain commit, where the outcome of a commit is unknown.
- Scalar aggregates (`Sum`, `Min`, `Max`, `Average`).
- Writing through a collection (a collection is read-only), a cascade delete (there is none), and a many-to-many link entity.
- A schema mismatch with CheckOnly. The second model opens a schema that matches, so the failure case is not shown.

The rollback shown is the one after a value that cannot be stored (a local time). The sample does not show a rollback after a database error.

If a SQL Server application starts while another instance is creating the schema, `CheckOnly` rechecks an incomplete
catalog after the creator releases its lock. A check that stays blocked raises `SpoLockTimeoutException`.
See [SQL Server lock errors](../site/sql-server.md#transactions-and-row-locks).

For tracing a sample with `LogParameterValues()`, the log can show an ordinary field's value in the same statement as a
redacted field. Values without a field link stay redacted. [Diagnostics](../site/diagnostics.md)

## MiddleTier

An ASP.NET Core server with the application's own JWT sign-in and a console client that uses a remote ObjectSpace: a filtered list, keyset paging, an insert with a sequential number, an uncertain commit and its outcome, a named server action and a refusal. See [MiddleTier/README.md](MiddleTier/README.md).

## SpoExample.Migrate

If you enable change auditing when adapting this sample, `MigrateAsync` records each upgrade step that runs with existing
audit tables in the same transaction as its migration history. [Schema migration audit](../site/audit.md#schema-migrations)

For a field that gets its value from a database default on insert, the migrations guide shows a model declaration with a static expression and database read-back. See [Declared column defaults](../site/migrations.md#declared-column-defaults).

The one supported way to migrate without a middle tier: an explicit step that the application runs at install, at
upgrade or as its own command, never at ordinary startup. The application's normal start uses `SchemaMode` `RequireCurrent`
and refuses an old database; this step brings the database up to date.

`SpoExample.Migrate` reads `appsettings.json` (section `Spo`: `Database`, `ConnectionString`, `SchemaMode`), registers the
model of `SpoExample.Module` with `AddSpo`, and prints the migration status from `ISpoObjectSpaceFactory.GetMigrationStatusAsync`.
On an empty database or one with pending migrations it calls `MigrateAsync` and prints the status again. On a current database
it reports that nothing is pending. Any other state (a database not under migrations, newer than the application, or with a
changed migration) changes nothing and exits with 1, so a person decides. The SQLite file `spo-migrate-sample.db` is created in
the current directory; delete it to start again.

```bash
dotnet run --project samples/SpoExample.Migrate
```

For deployments with a resolved data layer, an export command can preview a single target with
`factory.GenerateMigrationScriptAsync(dataLayer: "billing", targetKey: tenantKey, cancellationToken)` before migrating that target.

First run on an empty database:

```text
Before: Empty
  stream app: at -, latest 0, pending 0
Installing the schema...
After: Current
  stream app: at 0, latest 0, pending 0
```

Second run:

```text
Before: Current
  stream app: at 0, latest 0, pending 0
Nothing pending: the database is current.
```

To use PostgreSQL, set `Database` to `postgresql` and `ConnectionString` to a connection string from your own environment.

The console sample opens a hand-written schema in `CheckOnly` mode. For an existing schema with different catalog
types, compare the modeled fields with the [accepted existing column types](../site/existing-databases.md#accepted-types-for-existing-columns).

For an adopted table with archived references, declare the stored end with
`[SpoAssociation("Archive-Customer", ForeignKey = false)]` alongside its `[SpoField]`. The
[existing-database example](../site/existing-databases.md#associations-on-an-existing-schema) shows the reference declaration.

Since `0.1.0-alpha.7`: for a read-only inventory of an existing SQLite or PostgreSQL schema, see the Tooling catalog example
in [Inspect an existing schema](../site/existing-databases.md#inspect-an-existing-schema).
To export the pending SQL for an administrator, use the same factory and call `GenerateMigrationScriptAsync`.
The [migration guide](../site/migrations.md#export-a-pending-migration-script) shows how to write the result to a file.

[SpoExample.Scaffold](SpoExample.Scaffold/README.md) reads an existing SQLite catalog, writes entity
classes and the identifier registry, and opens the generated model with `CheckOnly`.

### Configure a built-in password policy

Since `0.1.0-alpha.6`, this example configures the Security package's password policy and hashing limits.
Applications can use these policy methods to validate and generate passwords as part of their own workflow.

```csharp
var policy = new SpoPasswordPolicy(minimumLength: 18, requireDigit: true);
var definition = new SpoModelBuilder()
    .UseSecurity(policy, options => options.PasswordHashing(maxConcurrentPasswordHashes: 2))
    .Define();

var generated = policy.GeneratePassword();
var accepted = policy.CheckPolicy(generated);
```

The configured hashing costs apply to new credentials. Verification of an eligible older credential can request rehashing; a credential below the absolute verification floor requires replacement.

### Onboard the first built-in administrator

Run the [SQLite onboarding sample](SpoExample.Onboarding/README.md) to create the first user with password replacement required and administrative access in each company. Use `ISpoUserService` for authorized credential and account-lock changes; only administrators may alter an administrator's role or company assignments.

## Generate a SQLite console sample

Available since `0.1.0-alpha.7`.

[`templates/spo-app`](../templates/README.md) generates a console project that saves and reloads a note.
`scripts/test-templates.sh` builds the packages for a local feed and runs the generated app.

For local security examples, see the [context items walkthrough](../site/security.md#local-application-items).
It shows how to attach the selected company during issuance and read it from the resulting context.

## Frelis SPO documentation tool

The [standalone MCP tool](../src/Frelis.SPO.Mcp/README.md) can search and fetch the documentation that describes
these samples. The guide shows how to pack the tool locally and start it from an MCP client.
