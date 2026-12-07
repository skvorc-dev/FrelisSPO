# Existing databases

<!-- spo-feature: schema_check_only, column_mapping, storage_formats -->
Since `0.1.0-alpha.1`

**Status: tested on SQLite.** The behaviour below is covered by `tests/Frelis.SPO.Tests.SQLite/SchemaCheckOnlyTests.cs`, `NamingConventionTests.cs`, `TablePrefixTests.cs`, `StorageFormatTests.cs`, `DateTimeTextUtcTests.cs`, `LiteObjectSaveTests.cs`, `PerEntityBaseObjectTests.cs`, `BaseObjectSwitchTests.cs`, `ColumnNameTests.cs` and `BaseColumnNameTests.cs`, and the name rules by `tests/Frelis.SPO.Tests.Unit/NameConversionTests.cs`.
Frelis SPO can open a database whose schema is owned by your own migration scripts. It can also create the schema when the database is empty. Both modes check the model against the database and fail closed.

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
- extra tables are ignored.

A mismatch throws `SpoSchemaMismatchException` (code `SPO1004`) and changes nothing. One check reports every difference it finds, in model order: `Differences` lists them all, and the first one is also exposed as `Kind`, `Table` and `Column`. The message names the first three and counts the rest. Each difference has one of these kinds:

| Kind (`SpoSchemaMismatchKind`) | Meaning |
|---|---|
| `MissingTable` | A model table does not exist in the database. |
| `MissingColumn` | A model column does not exist in its table. |
| `ColumnDiffers` | A column has a different storage type or nullability. |
| `KeyDiffers` | The primary key columns differ. |
| `MissingIndex` | An index of the model does not exist under its name (`CheckOnly` and the migration modes; `SpoSchemaDifference.Index` names it). |
| `IndexDiffers` | An index has other columns, another column order, another uniqueness or another condition. |
| `ForeignKeyMissing` | Only in tenant mode (planned): no foreign key with the model's columns, referred table and columns; the difference names the table and the columns, never a constraint name. |
| `ExtraColumn` | A column the model does not have, which is not allowed. |
| `MissingView` | A model [view](views.md) does not exist in the database. |
| `ViewDiffers` | A model [view](views.md) exists, but its columns differ in name or order, or in storage type where the provider reports one (see [Views](views.md)). |

The kinds come from the `SchemaCheckOnlyTests` cases: `MissingTableIsReportedAndNothingIsWritten`, `MissingColumnIsReportedAndNothingIsWritten`, `ColumnTypeOrNullabilityDifferenceIsReported`, `DifferentPrimaryKeyIsReported`, and `ExtraNotNullColumnWithoutDefaultIsRejected`.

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

| Setting | Default | Other format | What it stores | Source |
|---|---|---|---|---|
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

- **`CheckOnly` asks for the column**, with the target's key type and the nullability of the property, and names it when it is
  missing. It does not require the foreign key and does not check it.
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
- A migration adds a reference column with its foreign key and its index
  (`ReferenceColumnTests.AMigrationThatAddsAReferenceColumnWithItsIndexReplaysToTheModel`) and creates a link table like any
  table (`ManyToManyTests.AMigrationThatCreatesTheLinkTablesReplaysToTheModel`).

## Indexes and string lengths on an existing schema

`CheckOnly` requires every index of the model, declared with `[SpoIndex]` or made for a reference or a sequential number, by
name with its columns, uniqueness and condition. On an adopted schema that means:

- An index the database already has is declared with its own name: `[SpoIndex(nameof(Email), Unique = true, Name = "uq_customers_email")]`.
  A declared name is used as written.
- An index the model does not know is no difference: the database may have more indexes than the model.
- A text column with a length is declared with `[SpoMaxLength(n)]`, where `n` is the column's length. On PostgreSQL and SQL Server the
  check compares the length; SQLite stores none.

See [Indexes and string lengths](indexes.md).

## Not supported yet

These are planned. Planned means unavailable: do not rely on them.

- Storage formats other than the ones listed under [Storage formats](#storage-formats).
- Composite primary keys. Not planned in this version.
- Mapping a hierarchy onto an existing type column of another product, and an existing database that already stores a hierarchy in another shape. `CheckOnly` of a model with an [inheritance hierarchy](inheritance.md) or a [complex value type](value-types.md) names the missing `spo_type` column, derived column, own table or member column.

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
