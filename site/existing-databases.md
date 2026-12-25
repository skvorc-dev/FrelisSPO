# Existing databases

<!-- spo-feature: schema_check_only, column_mapping, storage_formats -->
Available since `0.1.0-alpha.1`. Current pre-release: `0.1.0-alpha.7`.

**Status: tested on SQLite.** The behaviour below is covered by `tests/Frelis.SPO.Tests.SQLite/SchemaCheckOnlyTests.cs`, `NamingConventionTests.cs`, `TablePrefixTests.cs`, `StorageFormatTests.cs`, `DateTimeTextUtcTests.cs`, `LiteObjectSaveTests.cs`, `PerEntityBaseObjectTests.cs`, `BaseObjectSwitchTests.cs`, `ColumnNameTests.cs` and `BaseColumnNameTests.cs`, and the name rules by `tests/Frelis.SPO.Tests.Unit/NameConversionTests.cs`.
Frelis SPO can open a database whose schema is owned by your own migration scripts. It can also create the schema when the database is empty. Both modes check the model against the database and fail closed.

## Inspect an existing schema

Catalog inspection and source scaffolding are available since `0.1.0-alpha.7`.

Add `Frelis.SPO.Tooling` to an inspection or scaffolding project. Pass an open SQLite or PostgreSQL
connection that can read the catalog. The caller owns the connection.

```csharp
var reader = new PostgreSqlCatalogReader();
var catalog = await reader.ReadAsync(connection, new CatalogReadOptions
{
    Schema = "billing",
    IncludeTables = ["inv_customer", "inv_invoice"],
    TablePrefix = "inv_"
}, cancellationToken);
Console.WriteLine(catalog.ToJson());
```

`SqliteCatalogReader` reads SQLite's `main` schema. The filters use exact database names.
`ExcludeTables` takes precedence over `IncludeTables`. A table keeps its physical name, and the stripped
name is available as `UnprefixedName`. Views are listed for the selected schema.

The result includes ordered columns and keys, indexes and their filters, generated keys, and view columns.
SQLite foreign-key target column names use the spelling from the catalog, with ASCII-only case-insensitive matching.
Columns such as `Ä` and `ä` remain distinct.
An unsupported type keeps its native name and appears as `"unsupported"` in JSON. The output describes
the schema and any declared defaults. It contains no application rows.


## Generate entity source

`SpoScaffolder.Generate` turns a catalog into attributed entity classes, a module and `spo-ids.json`.
Keep the registry and pass its contents in `ScaffoldOptions.ExistingRegistryJson` on the next run to retain
the entity IDs and field numbers.
Scaffolded entity records store the exact physical schema and table name. The registered table keeps its class name, entity ID and field numbers when a new table would become the same class. New tables get free class names, including when a previously registered table is outside the current catalog selection.
Older registry files without physical bindings still load. If their class names map unambiguously, regeneration adds the physical bindings. If several tables would become the same class and the older registry knows only some of those names, or a legacy class name matches only by case, `Generate` throws instead of guessing which table owns which ID. If a migration deliberately renames a table or moves it to another schema, review and update its recorded physical binding before regenerating.

Review `ScaffoldResult.Report` before using the classes. The writer reports identifiers the runtime rejects,
unsupported column types, missing or composite primary keys, and foreign keys that need a manual mapping.
`UnmappedColumns` controls whether a table with an unmappable column is skipped or has a comment at that
column. Physical names are preserved in attributes for accepted C# renames. Use the generated module's
`Configure` method to register its entities and any configured audit column names.
A quoted identifier in a recognized soft-delete partial index must exactly match the configured delete column name, including case. Other filters appear in the report for manual mapping.

The [SQLite scaffold sample](https://github.com/skvorc-dev/FrelisSPO/blob/main/samples/SpoExample.Scaffold/README.md) builds the generated code with
registry enforcement and checks it against the existing database with `CheckOnly` and an adoption baseline. See the [tooling guide](tooling.md#scaffold-source-from-an-existing-database) for mapping and report rules.

## Check the schema instead of creating it

Use `CheckOnly` when migration scripts own the schema. Frelis SPO then runs no DDL, ever:

```csharp
new SpoModelBuilder().AddModule<ShipmentModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(new SqliteProvider())
    .OpenObjectSpace($"Data Source={_path}");
```

Source: `SchemaCheckOnlyTests`, the `OpenCheckOnly` helper.

`CheckOnly` checks the following:

- every model table exists; an empty database fails with a missing table and is not created;
- every model column exists, with the storage type and nullability the model needs;
- the primary key columns match the model;
- an extra column is allowed only when it is nullable or has a default; an extra `NOT NULL` column without a default fails;
- a generated many-to-many link table accepts only its two endpoint key columns and any isolation columns;
- extra tables are ignored.

A mismatch throws `SpoSchemaMismatchException` (code `SPO1004`) and changes nothing. One check reports every difference it finds, in model order: `Differences` lists them all, and the first one is also exposed as `Kind`, `Table` and `Column`. The message names the first three and counts the rest. It also names the first extended link table if the first three did not include one. Each difference has one of these kinds:

| Kind (`SpoSchemaMismatchKind`) | Meaning |
|---|---|
| `MissingTable` | A model table does not exist in the database. |
| `MissingColumn` | A model column does not exist in its table. |
| `ColumnDiffers` | A column has a different storage type or nullability. |
| `KeyDiffers` | The primary key columns differ. |
| `MissingIndex` | An index of the model does not exist under its name (`CheckOnly` and the migration modes; `SpoSchemaDifference.Index` names it). |
| `IndexDiffers` | An index has other columns, another column order, another uniqueness or another condition. |
| `ForeignKeyMissing` | Only in tenant or company mode, with `CheckOnly` and in the verification after a migration: no foreign key with the model's columns, referred table and columns; the difference names the table and the columns, never a constraint name. A reference with `ForeignKey = false` is not checked. |
| `GeneratedLinkTableHasExtraColumns` | A generated many-to-many link table contains more columns. Map the table as a link class. |
| `ExtraColumn` | A column the model does not have, which is not allowed. |
| `TypeRowMissing` | The existing hierarchy type table has no row for a model class. |
| `TypeRowDiffers` | The type IDs conflict with another class or with the mapping already loaded for the bound model. |
| `MissingView` | A model [view](views.md) does not exist in the database. |
| `ViewDiffers` | A model [view](views.md) exists, but its columns differ in name or order, or in storage type where the provider reports one (see [Views](views.md)). |

The kinds come from the `SchemaCheckOnlyTests` cases: `MissingTableIsReportedAndNothingIsWritten`, `MissingColumnIsReportedAndNothingIsWritten`, `ColumnTypeOrNullabilityDifferenceIsReported`, `DifferentPrimaryKeyIsReported`, and `ExtraNotNullColumnWithoutDefaultIsRejected`.

## Existing link tables with their own columns

A generated many-to-many association expects a table containing just the endpoint keys and any tenant or company
columns. When an existing table also has a key, counter, delete marker or application column, `CheckOnly` names the
table and asks you to map it as a link class. This also applies when the extra column allows null or has a default.

For example, consider an existing `ProjectMembers` table on SQLite or PostgreSQL. It has a generated `Id`, references
named `Project` and `Member`, a nullable integer `DeletedMark`, a nullable integer `LockCount` and the audit columns.
Map it as an ordinary entity and register its metadata alongside the two endpoint entities in your module.

```csharp
[SpoEntity("060bae82-4f4b-4287-8fd5-80f92099fd31", Table = "ProjectMembers")]
[SpoDatabaseKey]
[SpoLegacyColumns(SoftDeleteMarker = "DeletedMark", LockCounter = "LockCount")]
public partial class ProjectMembership : SPOObject<long>
{
    [SpoField(1), SpoAssociation("ProjectMembership-Project")]
    public partial Project Project { get; set; }

    [SpoField(2), SpoAssociation("ProjectMembership-Member")]
    public partial Member Member { get; set; }
}
```

Query `ProjectMembership` for a project's members. Create a membership and set both references to add a link. Call
`Delete` to set the existing marker and `Restore` to clear it. An older client can keep reading the rows whose
`DeletedMark` is null. For an example that creates the tables with raw SQL, adopts them at a declared baseline and
verifies the resulting rows through both paths, see `LegacyWiringTests`. The `SideBySideTests` suite in
`tests/Frelis.SPO.Tests.Conformance/SideBySide` pairs ObjectSpace with a separate SQL client on a file-backed SQLite
database or a PostgreSQL schema. It applies the nullable audit-column migration as a script before opening ObjectSpace
in `CheckOnly` mode, then interleaves inserts, counter-checked updates, deletes, restores and writes to an explicit link
table on the older application's physical column types.

## When the check runs

A model runs the schema check, in its schema mode, **once per database: at the first open of that database**. After a successful check later
opens of the same database run no schema statement at all, in every mode, including `RequireCurrent` and `Migrate`. A failed check is not
remembered, so the next open checks again. "The same database" is the database file's full path on SQLite and the data source's connection
string on PostgreSQL (for a connection you pass yourself, that connection's connection string, so a schema chosen later with `SET search_path`
is not seen); each schema mode keeps its own record.

What this means while the application runs:

- **Restart the application after a migration or any other schema change.** A schema changed under a running application is not looked for:
  the first statement that touches the change fails with the database's own error, not with `SPO1004`, and a column the model does not know
  goes unnoticed until then. The same holds for a database file that is deleted or replaced while the application runs.
- A new `SpoModel` checks again; so does another schema mode on the same database.
- A SQLite in-memory or temporary database is new on every connection, so it is created or checked at every open. A named in-memory
  database shared between connections (`Mode=Memory;Cache=Shared`) is checked at every open as well.
- Tables that `CreateOrCheck` creates inside a transaction you own are not remembered, because your rollback removes them again.

Source: `SchemaCheckAtFirstOpenTests`, `SchemaCheckOnceTests`, `PostgreSqlSchemaCheckOnceTests`, `MigrationHistoryTests.RequireCurrentReadsTheHistoryOnceByDefault`.

### Checking at every open

**Experimental** ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)). To find a schema change made
outside Frelis SPO at the next open, without a restart, turn the per-open check on when you build the model:

```csharp
var model = new SpoModelBuilder()
    .AddModule<AppModule>()
    .CheckSchemaOnEveryOpen()
    .Build(provider);
```

Every open then asks the database whether the checked schema is unchanged, as cheaply as the database allows, and runs the full check
again after a change. It costs one extra statement per open.

On SQLite, in `CreateOrCheck` or `CheckOnly` mode, each open reads SQLite's `schema_version` and a hash of the definitions of the model's
tables. SQLite raises that number on every schema change, also one made by another tool or connection, so the next open after such a change
checks again and fails closed as above. The hash covers the case the number cannot: a file replaced by another database (a restore, a
redeploy) that happens to have the same number. With the option every open in `RequireCurrent` and `Migrate` runs the full check, which
reads the migration history.
Source: `SchemaCheckOnceTests`, `MigrationHistoryTests.RequireCurrentReadsTheHistoryAtEveryOpenOfTheSameModelWithTheOptIn`.

PostgreSQL has no such counter. With the option each open in `CreateOrCheck` or `CheckOnly` mode runs one catalog query that hashes exactly what the
check compares for the model's tables in the current schema: each table's identity, its columns with type, nullability, default, identity and
generated state, and its primary key. When the hash equals one the model has already checked in the same mode, the full check is skipped; any
other value runs the full check again. The query needs no extra rights and creates nothing in the database. Other tables, indexes, triggers
and constraints do not change the hash, because the check ignores them. `RequireCurrent` and `Migrate` read the migration history at every
open. Source: `PostgreSqlSchemaCheckOnceTests`.
For a model with many tables an administrator can install an opt-in schema change counter that makes this query unnecessary while nothing
changed; see [PostgreSQL](postgresql.md#schema-check-at-open-and-the-opt-in-schema-change-counter).

A database written by hand that matches the model works in `CheckOnly` mode. The statement below is the one `NamingConventionTests.CheckOnlyAcceptsAHandWrittenSnakeCaseSchema` runs, with the C# escapes removed:

```sql
CREATE TABLE "media_items" ("id" BLOB NOT NULL, "created_at" INTEGER NOT NULL, "modified_at" INTEGER NOT NULL, "is_deleted" INTEGER NOT NULL, "deleted_at" INTEGER, "version" INTEGER NOT NULL, "title" TEXT NOT NULL, "last_played" INTEGER, "duration_ms" INTEGER NOT NULL, PRIMARY KEY ("id"))
```

`CreateOrCheck` is the default. It creates the schema in an empty database and otherwise needs an exact match. It does not check the primary key, and it rejects any extra column.

## Move an application while the older client keeps running

1. Map the existing table names, keys, references and ordinary field types. Keep the older application's key
   assignment and concurrency rules when choosing the entity attributes.
2. Run `CheckOnly` against a copy of the database. Correct the model for genuine differences. If a legacy-mapped
   class needs audit columns, apply the reviewed additive migration script through the existing deployment process
   and check again. The older writer can still omit those columns.
3. Keep using `CheckOnly` if the existing deployment owns the schema. If Frelis SPO will run future migrations,
   export the compatible model's snapshot, declare its baseline, and adopt the database. The structure check
   records adoption in migration history. [Adopting a database](migrations.md#adopt-an-existing-database)
4. Verify reads and writes with both clients using a disposable copy. In particular, verify that each accepts
   the other's inserts and agrees on which rows are live and on the current lock counter.

### Keys generated by the database

Put `[SpoDatabaseKey]` on a class with an `int` or `long` key, on the root
when the class uses inheritance. SQLite accepts an existing rowid key. PostgreSQL accepts an identity, serial
column or sequence default. Since `0.1.0-alpha.7`: SQL Server uses an identity column and validates it during
`CheckOnly`. SQL Server live conformance is checked in the provider gate. SQLite tenant mode
refuses this mapping (SPO1492). See [generated-key migrations](migrations.md#generated-key-migrations).

Call `CreateObject<T>()` and let the database assign the key. `Id` is zero until the insert reads the key back.
The saving hooks see zero, and `OnSaved` sees the assigned key. A rolled-back insert leaves the key pending. A rollback
of a transaction block clears the generated keys from its undone inserts. Gaps are normal. Use a separate sequential
property for a business number that needs its own numbering rules. Prefer an application-assigned key when a stable
identifier is needed before the insert, such as for an offline queue.

### Legacy delete and version columns

Both mappings are experimental on SQLite and PostgreSQL. Declare one or both using `[SpoLegacyColumns]` on an
`SPOObject<TKey>` class. Model-wide defaults use `UseLegacyColumns`, and an explicit class mapping takes precedence.

| Column | Read and write rules |
|---|---|
| `SoftDeleteMarker` | A nullable integer replaces the standard delete fields. Null means live. Any stored value means deleted. A delete stamps a positive marker and a restore clears it. `DeletedAt` and `DeletedBy` stay null. |
| `LockCounter` | A nullable 32-bit integer replaces `Version`. Null reads as zero. An insert starts at zero. A write matches the expected counter, treating null as zero, and increments it when the row survives the write. A mismatch fails with a concurrency error. |

A unique index declared for live rows uses the marker's `IS NULL` predicate. The index that enforces sequential
numbers keeps soft-deleted rows in its range, so those numbers remain reserved. Bulk update and bulk soft delete
are unavailable on a lock-counter class.

The nullable created and modified audit columns describe writes made through Frelis SPO. An older client can
omit them and leave their existing values alone. An unknown time reads as `default(DateTime)`, and an unknown actor
reads as null.

### Tables in a named schema

**Experimental on PostgreSQL.** Set `Schema` on `[SpoEntity]` for one class or use `UseSchema` to set the model's
default. Migrations take a separate `schema:` argument, and SQL quotes the schema and table identifiers independently.
`CheckOnly` reports a missing schema. SQLite and the SQL Server provider refuse explicit named-schema models.
Named schemas are unavailable with tenant or company mode.

### Existing integer hierarchy type columns

<!-- spo-feature: legacy_type_column -->
Since `0.1.0-alpha.5`

This experimental mapping reads the existing integer discriminator and type table for a hierarchy. Declare the column
and the three type-table identifiers on the root. Give each derived class its existing name if that differs from its
fully qualified CLR name.

```csharp
[SpoLegacyTypeColumn("type_id", TypeTable = "object_types", IdColumn = "id", NameColumn = "type_name")]
[SpoTypeName("FormerApp.Document")]
[SpoEntity("86522add-19bc-4fa8-b879-3ab5c77c52fc", Table = "documents")]
public partial class Document : SPOLiteObject<Guid>
{
    [SpoField(1)]
    public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
}
```

The type table maps each name to its database's integer ID. Each data layer loads its own map at activation. A null
discriminator reads as the root class. An unknown ID fails with `SPO1188`. A view over a class of the hierarchy finds the
IDs by type name in the type table, so the same view works on every database.

`CheckOnly` reports a missing class row. `Migrate` and `CreateOrCheck` use the type table's own key generator to
insert it. On PostgreSQL the row is added while the type table is locked, after its sequence or identity is moved past
the largest ID, so IDs the other application wrote by hand are not handed out again. If the table cannot generate the
ID, add the row in the application's migration (`SPO1508`). The mapping
requires an existing type table. It supports SQLite and PostgreSQL. SQL Server can read existing IDs, with missing
rows entered by the application.

Type names must be unique within the hierarchy. A data subject or class with a protected property cannot participate
(`SPO1509`). Marker formats other than the nullable integer and per-property converters are unavailable.

## Use the naming convention of the database

If the database uses `snake_case` or all-lower-case names, set the convention once. It applies to table and column names, including the columns of `SPOBaseObject`:

```csharp
new SpoModelBuilder().AddModule<TModule>().UseNamingConvention(convention).UseSchemaMode(mode);
```

Source: the `Builder` helper in `NamingConventionTests`.

| C# name | SnakeCase (`SpoNamingConvention.SnakeCase`) | LowerCase (`SpoNamingConvention.LowerCase`) | Source |
|---|---|---|---|
| `Id` | `id` | `id` | `NameConversionTests.SnakeCaseFollowsTheConvention` / `LowerCaseFollowsTheConvention` |
| `IsDeleted` | `is_deleted` | `isdeleted` | same |
| `LastPlayed` | `last_played` | `lastplayed` | same |
| `DurationMs` | `duration_ms` | `durationms` | same |
| `HTTPServer` | `http_server` | `httpserver` | same |
| `Url2Fa` | `url2_fa` | `url2fa` | same |

`SpoNamingConvention.None` is the default and keeps the C# names. `SnakeCase` puts underscores before word boundaries, while `LowerCase` lowers all letters without separators (`LastPlayed` → `lastplayed`). The naming convention is part of the model, so every ObjectSpace from that model uses the same names.

## Choose a table name

A table name follows the convention unless the entity sets its own name. An explicit name is used exactly as written and is validated as an identifier (`SPO1003`):

```csharp
[SpoEntity("7a2c9e41-0b3d-4f58-9e6a-1d4c8b2f7e90", Table = "media_items")]
public partial class MediaItem : SPOBaseObject
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public DateTime? LastPlayed { get => field; set => SetPropertyValue(nameof(LastPlayed), ref field, value); }
    [SpoField(3)] public int DurationMs { get => field; set => SetPropertyValue(nameof(DurationMs), ref field, value); }
}
```

Source: `NamingConventionTests.cs`. With `SnakeCase`, `MediaItem` maps to the table `media_items`, its columns to `last_played` and `duration_ms`.

A property can name its column explicitly with `[SpoColumn("name")]`. The explicit name wins over the convention and is validated as an identifier (SPO1003). It applies to the entity's own properties. The base columns (`Id`, `CreatedAt`, `ModifiedAt`, `IsDeleted`, `DeletedAt`, `Version`) are renamed per entity with `[SpoBaseObject(ModifiedAtColumn = "updated_at")]`, or for the whole model with `UseBaseObject(o => o.Column(SpoBaseColumn.ModifiedAt, "updated_at"))`. The entity's name wins over the model's, and both win over the convention.

## Table prefixes

When several applications or modules share one database, table prefixes separate them:

1. **Application prefix** (`SpoModelBuilder.UseTablePrefix("app_")`): configured per deployment.
2. **Entity prefix** (`[SpoEntity(TablePrefix = "crm_")]`): set by the entity's developer.

Both prefixes stack: the full table name is `application prefix + (explicit Table, or entity prefix + converted name)`. For example, `app_` + `crm_` + `customer` yields `app_crm_customer`. An explicit `Table = "..."` replaces the entity prefix and converted name, but still receives the application prefix:

```csharp
new SpoModelBuilder()
    .AddModule<CrmModule>()
    .UseTablePrefix("app_")
    .UseNamingConvention(SpoNamingConvention.SnakeCase);
```

Prefixes are literal and are not altered by the naming convention. The combined table name is validated as a SQL identifier (`SPO1003`, checking syntax and the provider's maximum identifier length) and checked for table name collisions (`SPO1005`).

To enforce modular table naming across an application, call `RequireTablePrefix()`:

```csharp
new SpoModelBuilder()
    .AddModule<CrmModule>()
    .RequireTablePrefix();
```

If any entity in the model has neither its own `TablePrefix` nor an explicit `Table`, model activation fails with `SpoModelException` code `SPO1025` (`TablePrefixRequired`).

## Collisions are errors

Two properties of one entity that map to the same column name fail activation with `SPO1016`. Two entities that map to the same table name fail with `SPO1005`. Column names are compared without case, because SQLite compares them that way:

```csharp
[SpoEntity("e9f5c3ba-6d28-4a10-8c4e-0b7f2d1a6e53")]
public partial class ClashingNames : SPOBaseObject
{
    [SpoField(1)] public int HTTPServer { get => field; set => SetPropertyValue(nameof(HTTPServer), ref field, value); }
    [SpoField(2)] public int HttpServer { get => field; set => SetPropertyValue(nameof(HttpServer), ref field, value); }
}
```

Source: `NamingConventionTests.cs`. `ColumnNamesThatCollideAreRejectedAtActivation` checks `SPO1016` under all conventions, and `UserNameAndUsernameCollideUnderLowerCase` proves that properties whose names collide only when lowered (such as `UserName` and `Username`) fail activation.

## Register SQL functions and collations on every connection

A database can depend on SQL functions or collations that only the application provides, for example an index on `app_lower(Name)` or a column declared `COLLATE app_collation`. SQLite needs them on every connection that touches such a table, Frelis SPO's included. Register them in a hook that the provider runs on each connection it opens:

```csharp
var provider = new SqliteProvider(o => o.OnConnectionOpened(connection =>
{
    connection.CreateFunction<string?, string?>("app_lower", s => s?.ToLowerInvariant(), isDeterministic: true);
    connection.CreateCollation("app_collation", (a, b) => string.CompareOrdinal(a.ToLowerInvariant(), b.ToLowerInvariant()));
}));
```

The hook runs right after the connection is opened and before Frelis SPO runs any SQL on it. That includes the connection CheckOnly uses. Without it, Add and Delete fail on such a table, because SQLite cannot evaluate the index expression. Source: `ConnectionHookTests`.

This is a trust boundary. The hook runs your code with full access to the connection, and Frelis SPO does not check what it registers. Functions used in an index expression must be deterministic, which the hook declares with `isDeterministic: true`. If the hook throws, the connection is closed and the open fails with `SPO1023`, and the hook's exception is the inner exception. A later `OnConnectionOpened` call replaces the earlier hook.

## Storage formats

`UseStorageFormats` chooses how a model stores GUIDs, enums, `DateTimeOffset`, `DateTime` and `decimal`. The defaults are the standard formats, so an existing database needs nothing. A format is part of the model: `CheckOnly` checks it against the database and rejects a database written in another format.

A format applies only where the provider has no native type for the value. On PostgreSQL and SQL Server a `Guid` stays `uuid` / `uniqueidentifier`, a `DateTime` or `DateTimeOffset` stays the native timestamp type, and a `decimal` stays `numeric` / `decimal`, whatever the format says. So one model configuration works on every provider (`NativeTypeFormatTests.TextFormatsFitADatabaseCreatedWithoutThemWhereTheProviderHasNativeTypes`). Enum formats apply on every provider:

```csharp
new SpoModelBuilder().AddModule<TModule>()
    .UseStorageFormats(new SpoStorageFormats
    {
        Guid = SpoGuidFormat.TextLower,
        DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc,
        DateTime = SpoDateTimeFormat.TextUtc,
        Enum = SpoEnumFormat.TextCamelCase,
        Decimal = SpoDecimalFormat.ScaledInteger,
    })
    .Build(new SqliteProvider());
```

| Setting | Default | Other format | Source |
|---|---|---|---|
| `Guid` | `BlobBigEndian` (16 bytes) | `TextLower` (lower-case, hyphenated text) | `StorageFormatTests.TextLowerStoresLowerCaseHyphenatedTextAndRoundTrips` |
| `DateTimeOffset` | `TextRoundTrip` | `TextUtc` (27 characters, `yyyy-MM-ddTHH:mm:ss.ffffffZ`) | `StorageFormatTests.TextUtcStoresTwentySevenCharactersOfUtcText` |
| `DateTime` | `Ticks` (an integer) | `TextUtc` (the same text) | `DateTimeTextUtcTests.UtcTextIsTwentySevenCharactersAndTheBaseAuditColumnsFollowIt` |
| `Enum` | `Integer` | `TextCamelCase` (the member name, first letter lower-case), or `TextPascalCase` (the member name as declared) | `StorageFormatTests.TextCamelCaseStoresTheMemberNameWithALowerCaseFirstLetter`, `TextEnumFormatTests.OverrideStoresTheDeclaredNameAndWinsOverTheModelDefault` |
| `Decimal` | `Text` (invariant text, SQLite; not queryable) | `ScaledInteger` (the value × 10^scale as an `INTEGER`, SQLite; PostgreSQL is `numeric` either way) | `ScaledDecimalStorageTests.AScaledIntegerIsStoredAsTheValueTimesTenToTheScaleInAnIntegerColumn` |

Each format has its own rules, and the tests check them:

- `TextUtc` text compares in the same order as the instant, so `Where` and `OrderBy` work on it. `TextRoundTrip` `DateTimeOffset` is refused in `Where` and `OrderBy` (`StorageFormatTests.TextRoundTripStillRejectsDateTimeOffsetInWhereAndOrderBy`).
- A `DateTime` that is not UTC is rejected with `SPO1007`, and one with sub-microsecond ticks with `SPO1022`. Nothing is written in either case (`DateTimeTextUtcTests.ANonUtcValueIsRejectedWithSpo1007AndNothingIsWritten`, `SubMicrosecondTicksAreRejectedWithSpo1022AndNothingIsWritten`). A `TextUtc` `DateTimeOffset` with a non-zero offset is rejected with `SPO1018` (`StorageFormatTests.TextUtcRejectsANonZeroOffsetAndWritesNothing`).
- The base audit columns (`CreatedAt`, `ModifiedAt`, `DeletedAt`) follow the `DateTime` format. Under `TextUtc` their times are cut to the microsecond before they are stored (`DateTimeTextUtcTests.AuditTimesFromAClockWithFinerTicksAreCutToTheMicrosecond`).
- `TextCamelCase` stores `Gold` as `gold`. Two members that would store the same name, such as `Gold` and `gold`, are rejected when the model is built (`StorageFormatTests.TextCamelCaseRejectsTwoMembersThatWouldStoreTheSameName`). Ordering an enum column in this format is rejected (`TextCamelCaseRejectsOrderingInWhereAndOrderBy`).
- `[SpoPrecision(precision, scale)]` declares the size of a `decimal` property. PostgreSQL creates `numeric(precision, scale)`. On every provider a value with more fraction digits than `scale` or more integer digits than `precision - scale` is rejected with `SPO1039` and nothing is written, never rounded (`ScaledDecimalTests.AValueThatDoesNotFitTheDeclaredSizeIsRejectedWithSpo1039AndNothingIsWritten`); values read back carry the declared scale, so `1.5` saved with scale 2 reads `1.50` (`ScaledDecimalTests.ValuesReadBackWithTheDeclaredScale`).
- `ScaledInteger` needs `[SpoPrecision]` with a precision of at most 18 on every `decimal` property, else the model fails at activation with `SPO1040` (`ScaledDecimalTests.ScaledIntegerWithoutAUsableDeclaredSizeFailsAtActivationWithSpo1040`). It makes `decimal` queryable on SQLite: `Where`, `OrderBy`, `Min`, `Max`, `Sum`, `Average` (`ScaledDecimalTests.MinMaxSumAndAverageMatchLinqToObjects`). A query constant that does not fit the declared size is refused with `SPO1013`. The default `Text` format is unchanged and `decimal` stays refused in `Where` and `OrderBy` on SQLite (`ScaledDecimalStorageTests.TextDecimalsStillCannotBeFilteredOrSummedAndAreRefusedWithSpo1013`).
- `TextPascalCase` stores `Gold` as `Gold`, the declared name. Parsing is exact and case-sensitive: `gold` is not a member and its read fails with `SPO1019` (`TextEnumFormatTests.AStoredNameThatDiffersInCaseFailsTheRead`). Ordering is by name, not by value (see [querying](querying.md)).
- One enum property can choose its own format with `[SpoEnumFormat(SpoEnumFormat.TextPascalCase)]`. It wins over the model's `Enum` format for that property only. The source generator reports `SPO0039` on a property that is not an enum, or with a format that is not defined.
- `CheckOnly` rejects a database whose format differs, for example `StorageFormatTests.CheckOnlyRejectsAnEnumFormatThatDiffersFromTheDatabase`. It compares the storage type, and both text formats are `TEXT`, so `CheckOnly` cannot tell `TextCamelCase` from `TextPascalCase`. The migration snapshot records the format and does tell them apart.

## Lite objects

A `SPOLiteObject<TKey>` entity has its `Id` and its own properties only. It has no audit columns, no soft delete and no version. `Delete` removes the row, and the row is gone after the save:

```csharp
[SpoEntity("4d0c1f8e-2a6b-4c3d-9e7f-5a1b2c3d4e51")]
public partial class LiteNote : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
}
```

Source: `LiteObjectSaveTests`, the `LiteNote` class.

- `CreateObject<T>()` gives a new object a UUIDv7 `Id`, and `CreateObject<T>(key)` keeps the `Id` you pass (`LiteObjectSaveTests.AddWithEmptyKeyGetsAUuidV7AndSaves`, `AddWithAnExplicitKeyKeepsIt`).
- `Delete` is a real `DELETE` (`LiteObjectSaveTests.DeleteIsARealDeleteAndTheRowIsGone`). `IncludeDeleted()` on a lite object is not supported (`LiteObjectSaveTests.IncludeDeletedOnALiteObjectIsNotSupported`, `SPO1013`).
- A lite object has no version check. A save whose update or delete finds no row (it was removed since it was read) fails with `SPO1021`, writes nothing, and keeps the object tracked.
- A lite object and an `SPOBaseObject` entity can share one model. A save can soft-delete one and hard-delete the other (`LiteObjectSaveTests.MixedModelSoftDeletesAnSpoBaseObjectAndHardDeletesALiteObjectInOneSave`).
- `Id` is the key of every base class. Its column name is set with `[SpoBaseObject(IdColumn = "…")]` on the class or `UseBaseObject(o => o.Column(SpoBaseColumn.Id, "…"))` on the model, and the model setting also governs lite objects. The switch attributes and the other base column names are an error on a lite object (SPO0041).

## Switch SPOBaseObject features

A model can switch off soft delete and versioning for every `SPOObject<TKey>` and `SPOBaseObject` entity, and an entity can switch either on or off for itself with `[SpoSoftDelete(bool)]` and `[SpoVersioning(bool)]`. The model setting applies to every switch an entity does not name. Lite objects have neither switch. Audit times cannot be switched off:

```csharp
new SpoModelBuilder().AddModule<TModule>()
    .UseVersioning(false)
    .Build(new SqliteProvider());
```

```csharp
[SpoEntity("b1a2c3d4-0001-4000-8000-000000000001")]
[SpoSoftDelete(false)]
public partial class Gizmo : SPOBaseObject
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}
```

Source: `PerEntityBaseObjectTests`, the `Gizmo` and `Sprocket` classes. With the model above, `Gizmo` has a hard `Delete` (`PerEntityBaseObjectTests.DeleteIsHardWhereClassOrModelSwitchesSoftDeleteOff`). `Sprocket` names `[SpoVersioning(true)]` and keeps its version check (`PerEntityBaseObjectTests.VersioningIsCheckedOnlyForTheEntityThatKeepsIt`).

A switched-off column is not in the schema, so `CheckOnly` expects a database without it (`BaseObjectSwitchTests.CheckOnlyAcceptsHandWrittenDdlWithoutTheSwitchedOffColumns`). The switched-off features leave the schema, but the entity's own properties stay: the properties for the removed columns keep their default values.

## Map columns

A property can name its column with `[SpoColumn]`, and a base column can be renamed for one entity or for the whole model:

```csharp
[SpoEntity("5e1c7a20-3b8d-4f61-9a2e-0c4d6b8f1a01")]
public partial class Track : SPOBaseObject
{
    [SpoField(1)][SpoColumn("title_text")] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public int DurationMs { get => field; set => SetPropertyValue(nameof(DurationMs), ref field, value); }
    [SpoField(3)][SpoColumn("order")] public int Position { get => field; set => SetPropertyValue(nameof(Position), ref field, value); }
}
```

Source: `ColumnNameTests`, the `Track` class. An explicit name is used exactly as written, wins over the naming convention, and is validated as an identifier (`SPO1003`). `ColumnNameTests.SchemaUsesTheExplicitNamesAndTheConventionForTheRest` shows the schema, and `ColumnNameTests.TwoPropertiesThatNameTheSameColumnFailActivation` the collision check (`SPO1016`).

```csharp
[SpoBaseObject(ModifiedAtColumn = "updated_at")]
public partial class Invoice : SPOBaseObject
{
    [SpoField(1)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

new SpoModelBuilder().AddModule<BaseColumnModule>()
    .UseBaseObject(o => o.Column(SpoBaseColumn.ModifiedAt, "modified_at"))
    .Build(new SqliteProvider());
```

Source: `BaseColumnNameTests`, the `Invoice` class and the model. `Invoice` stores `ModifiedAt` as `updated_at`. Another entity in the same model stores it as `modified_at`, from the model's setting (`BaseColumnNameTests.EachEntityStoresModifiedAtUnderItsOwnName`). The entity's name wins over the model's, and both win over the convention (`BaseColumnNameTests.TheEntityNameWinsAndTheConventionNamesTheRestUnderSnakeCase`). Soft delete and the version check work on the renamed columns (`BaseColumnNameTests.SoftDeleteAndVersionCheckWorkOnRenamedColumns`).

## Associations on an existing schema

A reference property is one column that holds the target's `Id`, named after the property (`Customer`) or by `[SpoColumn]`
([associations](associations.md)). On a schema Frelis SPO did not create:

- **`CheckOnly` asks for the column**, with the target's key type and the nullability of the property. In tenant or company mode
  it also checks generated foreign keys by shape. Set `ForeignKey = false` on a stored reference to adopt a table that permits orphan rows.
- **`CheckOnly` asks for the index of the column**, under the name Frelis SPO gives it: `ix_<table>_<column>`, or the unique
  index `ux_<table>_<column>` of a one-to-one reference, which on a class with soft delete covers only the rows that are not
  soft-deleted (`WHERE <IsDeleted column> = false`; on SQL Server also `<column> IS NOT NULL` for a nullable column). A
  missing index is reported as `MissingIndex`, one with other columns, another order, another uniqueness or another
  condition as `IndexDiffers`, each with the index name in `SpoSchemaDifference.Index`. An index the model does not have is
  never a difference. Frelis SPO adds none of them to a table it did not create: create them with your own tool or with a
  migration (`CreateIndex`, `CreateUniqueIndex`). A database that an earlier release created with a `UNIQUE` clause for a
  one-to-one reference needs the unique index under that name once. Sources:
  `ReferenceColumnTests.CheckOnlyNamesAMissingReferenceColumn`,
  `ReferenceColumnTests.CheckOnlyRequiresTheIndexOfAReferenceAndNotTheForeignKey`, `SchemaIndexTests`.
- **Without the unique key** the database does not stop a second row for the same target of a one-to-one reference. Declare
  the key in your own migration when the rule matters.
- **Without foreign keys** the database accepts a row that refers to nothing. The guard in front of a real delete
  (`SPO1110`) still asks the database for referring rows and gives its readable error, but a referrer that another
  connection inserts at the same moment is not stopped: only a foreign key covers that race.
- **Without the index** a collection load and the delete guard scan the child table. Create an index on each reference
  column.
- **A many-to-many association needs its link table**: the name Frelis SPO derives from the table prefix and the
  association name, one column per class named after the class, with the key type of that class, and the pair as primary
  key. The schema check names a missing link table. Source: `ManyToManyTests.AMissingLinkTableIsNamedByTheSchemaCheck`.
- A scaffolded migration includes the declared reference column and index, along with its foreign key when enabled.
  Changing constraint generation for an existing column uses the existing foreign-key change refusal. Changing company ownership
  also needs an application migration when the index scope would otherwise be inferred from an omitted constraint.

```csharp
private Customer? historicalCustomer;

[SpoField(3), SpoAssociation("Archive-Customer", ForeignKey = false)]
public Customer? HistoricalCustomer
{
    get => historicalCustomer;
    set => SetPropertyValue(nameof(HistoricalCustomer), ref historicalCustomer, value);
}
```

In company mode `ForeignKey = false` is allowed where the target class is shared. A
reference from a company-owned class to a company-owned class is refused at activation (`SPO1647`): only the foreign key, which
contains the company column, keeps a row and its target in one company.

This reference still participates in query scoping and in the ObjectSpace delete guard. An existing row may keep an orphan key.
Loading its optional reference yields null when the target is missing from its scope. The database no longer enforces that
reference at write time when the adopted table lacks the constraint. Other stored references retain their own declarations.

## Indexes and string lengths on an existing schema

`CheckOnly` requires every index of the model, declared with `[SpoIndex]` or made for a reference or a sequential number, by
name with its columns, uniqueness and condition. On an adopted schema that means:

- An index the database already has is declared with its own name: `[SpoIndex(nameof(Email), Unique = true, Name = "uq_customers_email")]`.
  A declared name is used as written.
- An index the model does not know is no difference: the database may have more indexes than the model.
- A text column with a length is declared with `[SpoMaxLength(n)]`, where `n` is the column's length. On PostgreSQL and SQL Server the
  check compares the length; SQLite stores none.

See [Indexes and string lengths](indexes.md).

## Accepted types for existing columns

Under `CheckOnly` and migration adoption, Frelis SPO takes the physical types from the catalog. These forms apply to
ordinary mapped fields. Inherited audit, version, soft-delete, tenant and company columns still follow their own schema
contracts. A model-created schema uses the configured storage formats. `CreateOrCheck` still checks those forms exactly.

| Provider | CLR field type | Accepted physical types |
| --- | --- | --- |
| SQLite | `int` | `INTEGER` |
| SQLite | `long` | `INTEGER` |
| SQLite | `bool` | `INTEGER` |
| SQLite | `string` | `TEXT` |
| SQLite | `DateTime` | `TEXT (ISO-8601 UTC)` |
| SQLite | `decimal` | `TEXT`, `INTEGER (scaled)` |
| PostgreSQL | `int` | `smallint`, `integer`, `bigint` |
| PostgreSQL | `long` | `smallint`, `integer`, `bigint` |
| PostgreSQL | `bool` | `boolean`, `smallint (0/1)`, `integer (0/1)` |
| PostgreSQL | `string` | `text`, `varchar(n)`, `char(n)` |
| PostgreSQL | `Guid` | `uuid`, `char(36)`, `text` |
| PostgreSQL | `DateTime` | `timestamp with time zone`, `timestamp without time zone` |
| PostgreSQL | `decimal` | `numeric or numeric(p,s)` |
| SQL Server | `int` | `smallint`, `int`, `bigint` |
| SQL Server | `long` | `smallint`, `int`, `bigint` |
| SQL Server | `bool` | `bit`, `tinyint (0/1)`, `smallint (0/1)`, `int (0/1)` |
| SQL Server | `string` | `nvarchar(n/max)`, `nchar(n)` |
| SQL Server | `Guid` | `uniqueidentifier`, `nchar(36)`, `nvarchar(36)` |
| SQL Server | `DateTime` | `datetime2`, `datetime`, `datetimeoffset` |
| SQL Server | `decimal` | `decimal(p,s) or numeric(p,s)` |

- A fixed-width string loses its trailing spaces on read. Write the unpadded value. The physical width is checked before
  a write. String columns also obey the model's declared length and collation, where applicable. SQL Server accepts
  Unicode text. Non-Unicode `varchar` and `char` require a separate request.
- A lookup value (a comparison or an `IN` list) that is longer than a bounded or fixed-width string column matches no row and is not
  refused, but a value for a fixed-width column that ends in a space is refused with `SPO1105` however long it is, since the
  database would otherwise match the padded row.
- Integer booleans accept 0 and 1. Reads into `int` and writes into a narrower integer type are range-checked. A stored
  value the field cannot represent gives `SPO1036`. A write outside the column's range gives `SPO1506`.
- Text GUIDs use canonical lowercase hyphenated text. Key comparisons send parameters in the physical column type.
- A long `Contains` list over a mapped column is one array (PostgreSQL) or one JSON parameter (SQL Server, SQLite) instead of one
  parameter per value, so it has no length limit; its values are converted to the column's stored type, and a value outside
  a narrow integer column matches no row and fails nothing. SQL Server keeps one parameter per value (a list over about 2,100
  values is refused with `SPO1013`) for mapped `datetime`, `datetimeoffset` and `datetime2` with more than microseconds. A text
  GUID's JSON element takes the database's collation, so a column with another collation never fails on a conflict.
- PostgreSQL `timestamp without time zone` is read and written as UTC. Convert existing local-time data to UTC first.
  The existing-column conformance suite runs with a non-UTC PostgreSQL session.
  SQL Server `datetimeoffset` is read as a UTC `DateTime` and written at offset zero. `datetime` uses its native
  approximately 3.33 ms precision. `smalldatetime` is unsupported.
- SQLite ISO-8601 UTC text accepts `yyyy-MM-dd HH:mm:ss[.fffffff]` with a space or `T` and an optional final `Z`. The
  stored class must actually be text. The forms can be mixed: the same moment is one group key and one distinct value. The configured UTC ticks form is also recognized. Unix time and REAL are unsupported.
- SQLite checks the storage class of each adapted value. A scaled decimal uses the model's declared precision and scale,
  with at most 18 digits; to compare, sort or sum it in a query, also set `SpoDecimalFormat.ScaledInteger` in the model
  ([decimals](querying.md)), otherwise the query is refused with `SPO1013`. Text decimals use invariant text and cannot be compared or summed in SQL. On the server providers,
  a declared decimal type must hold the model's precision and scale. PostgreSQL unconstrained `numeric` is used when
  the field declares no precision. Floating-point and money types are unsupported.

An unsupported catalog type reports `SpoSchemaMismatchException` (`SPO1004`) before any rows are read or written. Its
`Differences` entry names the table, the column, the actual type and the accepted forms. Migration adoption reports its
typed adoption violation and includes the schema mismatch. ObjectSpace uses single-row writes when the checked layout needs
alternate statements. Live PostgreSQL and SQL Server conformance runs in the provider gate.

## Columns filled by the database

<!-- spo-feature: database_filled_columns -->
Since `0.1.0-alpha.5`

This experimental mapping works with SQLite and PostgreSQL. SQL Server refuses a model using it with `SPO1507`.

Use `[SpoDatabaseValue]` to map a column filled by a database default, computed expression or trigger. For example,
an application can keep a computed summary next to the value it edits.

```csharp
[SpoEntity("86522add-19bc-4fa8-b879-3ab5c77c52fb", Table = "meter_readings")]
public partial class MeterReading : SPOLiteObject<Guid>
{
    [SpoField(1)]
    public int Units { get => field; set => SetPropertyValue(nameof(Units), ref field, value); }

    private int? doubledUnits;

    [SpoField(2), SpoDatabaseValue(SpoDatabaseValueOn.InsertOrUpdate)]
    public int? DoubledUnits => GetPropertyValue(nameof(DoubledUnits), ref doubledUnits);
}
```

For an existing table, the application migration defines the column. This SQLite example adds a generated column
whose name matches the mapped property under the default naming convention.

```sql
ALTER TABLE "meter_readings"
    ADD COLUMN "DoubledUnits" INTEGER GENERATED ALWAYS AS ("Units" * 2) VIRTUAL;
```

Use `CheckOnly` after applying the application migration. The check compares the column's type and nullability.
When FrankenSPO creates the schema, it declares a plain column. Supply the expression, default or trigger in the
application's DDL for that database.

FrankenSPO leaves the column out of inserts and updates. `Insert` reads the value after each insert, and
`InsertOrUpdate` also reads it after each update. The read takes place after triggers have run, in the same transaction
and with the row's tenant and company scope. Each written row that needs read-back costs one extra SELECT. A denied
field stays unloaded. A successful read raises `PropertyChanged`, and the property can be used in queries.

Tests: `DatabaseValueTests`, `DatabaseValueSqliteTests` and `PostgreSqlDatabaseValueGoldenTests`.

## Existing database views

Use [an application-owned view](views.md#map-a-view-owned-by-the-application) to query an existing view without moving
its DDL into the model. The mapping declares a unique, non-null ID column and applies the tenant and company filters
when those modes are active.

## Not supported yet

These are planned. Planned means unavailable: do not rely on them.

- Storage forms outside [Storage formats](#storage-formats) and the [accepted types](#accepted-types-for-existing-columns).
- Composite primary keys. Not planned in this version.
- An existing database that stores a hierarchy in another shape than `spo_type` or an integer type column with a type table (`[SpoLegacyTypeColumn]`, experimental). `CheckOnly` of a model with an [inheritance hierarchy](inheritance.md) or a [complex value type](value-types.md) names the missing `spo_type` column, derived column, own table or member column.

## Gradual migration from existing data access (experimental)

An application that already holds a connection, and perhaps an open transaction, can open an ObjectSpace on it, so Frelis SPO and the existing
code write in one transaction while you switch over. This is the fix for "database is locked" when Frelis SPO's own connection tries to write while
your transaction holds the SQLite write lock.

```csharp
using var connection = new SqliteConnection(connectionString);
connection.Open();
using var transaction = connection.BeginTransaction();

// existing data access, on the same connection and transaction
ExistingCode.InsertOrder(connection, transaction, order);

using (var space = model.OpenObjectSpace(connection, transaction))
{
    space.CreateObject<Invoice>().OrderId = order.Id;
    space.CommitChanges();          // joins your transaction; nothing is committed to the database yet
}

transaction.Commit();               // your commit makes both visible; your rollback removes both
```

Rules, all covered by `ApplicationConnectionTests` on SQLite and PostgreSQL:

- Frelis SPO never opens, closes, commits, rolls back or disposes your connection or transaction; both stay usable after the ObjectSpace is disposed.
- With a transaction, each `CommitChanges` is a savepoint inside it: it is undone if that commit fails, and your other work in the transaction stays.
- After you roll back, dispose the ObjectSpace and open a new one: its tracking does not know the rows are gone.
- The schema is checked, never created or migrated, on your connection (`CheckOnly`, or `RequireCurrent` if the model was built with it). Pass `schemaMode: SpoSchemaMode.CreateOrCheck` to create tables in an empty database. `Migrate` is refused; run `ApplyMigrations` on a source Frelis SPO opens.
- A closed connection fails with SPO1062, a transaction of another connection with SPO1063, and on SQLite foreign keys that are off inside your open transaction with SPO1064.
- On SQLite the provider's connection hook is applied once to a connection you pass.
