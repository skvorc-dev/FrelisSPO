# Entity model

**Status: specified** for the 10.0 target. Available today: the three base classes, `[SpoEntity]` and `[SpoField]`,
three of the four property styles, the soft delete and versioning switches, names and stored formats. Inheritance,
value types, indexes, string length, delayed and alias properties and non-persistent classes are planned.

How a persistent class is declared and what the generator makes of it. Sources: D-37, D-74, D-75, D-76, D-77, D-84,
D-106, D-107, D-110, D-119, D-130, D-131, step files P1-F3,
P1-F2, P1-F2b, P1-F5e,
P1-F8. Keys have their own page: [keys](keys.md).

## Everything on the class — Available

The mapping is the class and its attributes (D-74). The source generator reads them at build time and emits metadata,
tracked setters, a factory and typed row readers and writers. A module lists its classes once (D-36). There is no
context class and no configuration class.

```csharp
[SpoEntity("0193a5c0-7b1e-7c3a-9d2f-4b6e8a1c2d3e")]
public partial class Customer : SPOBaseObject
{
    [SpoField(1)] public partial string Name { get; set; }
}
```

- `[SpoEntity("<guid>")]` gives the stable entity id. It never changes on a rename (D-37).
- `[SpoField(n)]` gives a positive field number, unique within the class and never reused. Entity field numbers are
  below 1000000; base-class fields start at 1000001 (D-43).
- Only `[SpoField]` properties are stored. Get-only properties never are.
- The generator reports missing, invalid or duplicate ids and non-partial classes as build errors. Duplicate entity
  ids across referenced assemblies are found at build time (SPO0043, SPO0045; step F2c-1).

## Three base classes — Available (step F3, D-110)

| Base class | Has | Delete |
|---|---|---|
| `SPOLiteObject<TKey>` | `Id` and change tracking | always a real `DELETE` |
| `SPOObject<TKey>` | plus created and modified times, "by" columns, soft delete, version | soft by default |
| `SPOBaseObject` | `SPOObject<Guid>`; the default | soft by default |

Every object has an `Id`, declared by `ISpoObject<TKey>`; `TKey` is `Guid`, `string`, `int` or `long`. There are no
plain classes and no `[SpoKey]` (D-75, D-110).

**Switches (D-77).** Soft delete and versioning are on by default on `SPOObject<TKey>`; `UseSoftDelete(false)` and
`UseVersioning(false)` switch them off for the model, `[SpoSoftDelete]` and `[SpoVersioning]` per class, and the class
wins. A switched-off feature leaves the model: no column, no filter, no check. Created and modified times cannot be
switched off; they are the audit floor (D-92).

**Setters of `Id` and system fields — Planned (card P1.F3.R3).** On `SPOObject<TKey>` and `SPOBaseObject`, `Id` and
the fields Frelis SPO fills get no public setter; a chosen key goes through `CreateObject<T>(key)`. On
`SPOLiteObject<TKey>` the application sets `Id`. The decision is being recorded with that card.

## Persistent properties (D-76)

| Style | How | Status |
|---|---|---|
| Generated `partial` property (the default) | The generator writes the setter | Available |
| Backing field | Hand-written, calls `SetPropertyValue(nameof(X), ref field, value)` | Available |
| No backing field | `GetPropertyValue` / `SetPropertyValue` | Available (generator and unit tests; no ObjectSpace round-trip test yet) |
| Delayed | `[SpoDelayed]`: left out of the default select, loaded on first read | Planned (step F5e) |

A hand-written `[SpoField]` setter that never calls `SetPropertyValue` is a build error (SPO0042). How a change is
noticed is on the [tracking](tracking.md) page.

**Notifications.** Every entity raises `PropertyChanged` (Available). `PropertyChanging` and the `OnChanging` override
(D-119) are built and not yet declared (step F4). They notify; they do not veto. Rules belong in `OnSaving` with
`Reject` ([commit pipeline](commit-pipeline.md)).

**Alias properties — Planned (step F5e, D-83, D-144).** `[SpoAlias]` marks a computed, expression-bodied property that
can be used in queries. The generator translates its C# body; it must give the same value in memory and in SQL on
every provider, or it is a build or activation error.

## Lifecycle hooks — Available

Entities override `AfterConstruction` (new objects only, run by `CreateObject`), `OnChanged`, `OnSaving`,
`OnSavingServer`, `OnSaved`, `OnDeleting`, `OnDeleted`, `OnLoading` and `OnLoaded`. Each has a sync and an async form.
When and in which order they run is on the [commit pipeline](commit-pipeline.md) page; the user guide with the rules and the
tests behind them is `site/hooks.md`. The feature manifest lists `lifecycle_hooks` as tested.

## Names and stored formats — Available

- **Names** (D-48, D-52, D-56): one naming convention per model (`None`, `SnakeCase`, `LowerCase`); an explicit table
  name on `[SpoEntity]`; `[SpoColumn]` per property; base columns renamed model-wide or per class; an application
  table prefix and an entity prefix that stack. Every resulting name passes the identifier rules (SPO1003) and a
  collision check.
- **Stored formats** (D-44, D-50, D-52, D-65, D-67): each CLR type has one default stored form per provider, and
  `SpoStorageFormats` offers a small fixed set of alternatives for existing schemas (for example `Guid` as text,
  `DateTime` as UTC text, `decimal` as a scaled integer with `[SpoPrecision]`). A value the stored form cannot hold is
  rejected when saved, never rounded or converted silently.
- **Portable semantics** (D-61): empty string stays distinct from NULL, NULL ordering follows LINQ to Objects, string
  comparison is ordinal and case-sensitive on every provider.

## Indexes and string length (step F8, D-130)

**Both are built: `[SpoIndex]` (card P1.F8.7) and `[SpoMaxLength]` (card P1.F8.8).**

`[SpoIndex(nameof(A), nameof(B), Unique = true, Name = "…", Condition = SpoIndexCondition.NotDeleted)]` on an entity class
declares an index on the columns of the named persistent properties (fields, references, inherited system properties), in
that order. Several attributes declare several indexes. `Name` is optional; without it the name is `ix_<table>_<columns>` or
`ux_<table>_<columns>`. `Condition` is `None`, `NotDeleted` (rows that are not soft-deleted) or `NotNull` (rows in which
every indexed column has a value). With soft delete, a unique index without `NotDeleted` keeps a soft-deleted row's values
taken. The generator reports mistakes as `SPO0055` to `SPO0059`; the model reports what only it can know as `SPO1118` to
`SPO1121`.

`[SpoMaxLength(n)]` on a `string` property declares its longest text; on a class it declares the length of the class's
`string` `Id`, and a reference to that class and a link table column that holds its key take the same length. The length is
counted as .NET counts it (`string.Length`, UTF-16 code units), which is never less than the characters a database counts, so
a value that passes always fits its column. A longer value fails the commit before a transaction opens (`SPO1077`), on insert
and on update, and a longer key is refused at `CreateObject<T>(key)`. A query may compare with a longer constant: it finds
nothing and does not throw. The column is `varchar(n)` on PostgreSQL and `nvarchar(n)` on SQL Server (`nvarchar(max)` above
4 000 characters, where only the value check bounds it); SQLite keeps `TEXT` and relies on the value check. `CheckOnly`
compares the length where the database has one. The audit columns `CreatedBy`, `ModifiedBy` and `DeletedBy` are bounded to
their 250 characters the same way. A migration changes a length with `ChangeMaxLength`: a longer one runs as it is, a shorter
one needs `AllowDataLoss` and still fails, with nothing changed, when a stored text is longer. An index condition is a
structured value rendered by the dialect, never text from input.

## Inheritance — Available, experimental (step F2b, D-84, D-143)

A persistent class may derive from another persistent class. `[SpoMapInheritance(ParentTable | OwnTable)]` is required
on every derived class (`SPO0078`): its fields become extra columns of the nearest ancestor table, or live in an own
table joined by `Id`. The guide is [inheritance mapping](../../site/inheritance.md); it names the tests behind each rule.

- The root table of a hierarchy with derived classes carries a type column `spo_type` holding the concrete class's
  entity id. The type of a row always comes from that column, never from which joined table has a row. Known types are
  kept in the system table `spo_types`, which is only added to and updated, never deleted from.
- A query over a base type returns objects of the right derived type; `OfType<T>()` and `is T` filter in SQL. A query
  over a derived class carries `spo_type IN (…)` also when the model knows no sibling.
- Field numbers are unique across a hierarchy, `[SpoBaseClass]` fields included. The identity map is keyed by root type
  and `Id`.
- System columns live only on the root row. A save across tables updates the root row every time (version and stamps);
  a delete removes own tables bottom-up before the root row.
- `[SpoBaseClass]` marks an abstract application class with shared fields and no table of its own.
- Built-in classes that applications may extend (users, files) reserve field numbers 1 to 999.
- A model without derived classes is untouched: no `spo_type` column and byte-identical SQL.
- Limits: loading a base type joins every own table of its descendants; an object's class cannot change; switching a class
  between the two modes on an existing database has no migration; filters declared on a derived class are not yet part of
  its keyed write statements (card P1.F2b.13).

An existing integer type column can carry the hierarchy instead (step F20, Planned; see
[existing databases](existing-databases.md)).

## Complex value types — Available, experimental (step F2b, D-131)

An immutable value type marked `[SpoValueType]` (an address, a money amount) is stored as columns
`<property column>_<member column>` of its owner. A nullable value is null when all its columns are NULL, so a nullable
property needs a member that cannot be null (`SPO0089`). No nesting in the first version, and no references,
collections or sequential members (`SPO0088`). Changes are tracked per member column, so an update writes only the
changed member columns; the original value is the whole value. Members are columns in queries (`Where`, `OrderBy`,
`GroupBy`, `Select`), in `SpoFilter` and in `[SpoIndex]` (path `"ShipTo.City"`); a whole value compares for equality
and null and is projected by `Select`. The guide is [complex value types](../../site/value-types.md).

## Non-persistent classes — Planned (step F5b, D-82)

`[SpoNonPersistent]` classes behave like entities (an `Id`, tracking, hooks, notifications) and are never stored. They
are left out of commit lists and audit. See nested and non-persistent ObjectSpaces on the
[ObjectSpace](objectspace.md) page.

## Built-in classes

| Class | Purpose | Status |
|---|---|---|
| `SpoFile`, `SpoImage` | [Files](files.md) | Planned (step F5d) |
| Users, roles, rules | [Security and tenancy](security-and-tenancy.md) | Planned (step F14) |
| `SPOBaseView` | Read-only [views](query.md) | Planned (step F19) |

## Id tooling

The build-time duplicate check is Available (step F2c-1). An optional committed registry `spo-ids.json`, code fixes
that insert a new entity id or the next free field number, and `dotnet new` templates are Planned (step F2c-2, D-97).

## Not offered

Plain classes without a base class; composite keys in new models (only later, as a mapping for existing databases,
D-118); per-class SQL overrides (D-105); JSON columns, runtime extension fields and per-property value converters
before `10.0.0` (D-99, D-141).
