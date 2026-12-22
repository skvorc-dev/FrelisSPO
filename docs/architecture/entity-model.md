# Entity model

**Status: specified** for the 10.0 target. Available today: the three base classes, `[SpoEntity]` and `[SpoField]`,
persistent properties that call `SetPropertyValue`, the soft delete and versioning switches, names and stored formats,
indexes and string length, inheritance, value types, delayed and alias properties and non-persistent classes (the last
five experimental). The ID registry checks entity IDs and field numbers at build time. IDE fixes for entity IDs
and tracking setters are experimental.

How a persistent class is declared and what the generator makes of it. Keys have their own page: [keys](keys.md).

## Everything on the class — Available

The mapping is the class and its attributes. The source generator reads them at build time and emits metadata,
tracked setters, a factory and typed row readers and writers. A module lists its classes once. There is no
context class and no configuration class.

```csharp
[SpoEntity("0193a5c0-7b1e-7c3a-9d2f-4b6e8a1c2d3e")]
public partial class Customer : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}
```

- `[SpoEntity("<guid>")]` gives the stable entity id. It never changes on a rename.
- `[SpoField(n)]` gives a positive field number, unique across the persistent hierarchy and never reused. Entity field numbers are
  below 1000000; base-class fields start at 1000001.
- Only `[SpoField]` properties are stored. Get-only properties never are.
- The generator reports missing, invalid or duplicate ids and non-partial classes as build errors. Duplicate entity
  ids across referenced assemblies are found at build time (SPO0043, SPO0045).

**Assign a new entity ID** is available in IDEs that load Roslyn code fixes. It writes a version-7 GUID for a missing,
invalid, duplicate or retired local declaration (`CS7036`, `SPO0002`, `SPO0003`, `SPO0043`, `SPO0195`). If the project
includes `spo-ids.json`, the entity action updates the source and registry together. The same action supplies a missing or invalid view ID (`SPO0100`) while keeping the view mapping. Keep the ID of an existing entity or view when renaming it.

## ID registry checks

A solution can commit `spo-ids.json` to record entity IDs and field numbers, including retired values. The Core package
adds the registry as an additional compiler file. `SpoIdRegistryPath` can select its location. A build checks the file
without editing it. Set `SpoIdRegistry` to `Off` to skip the checks, `Warn` to report warnings, or `Enforce` to make them
errors. A registry present with no explicit mode uses `Warn`.

The generator reports missing entries (`SPO0194`), reused retired values (`SPO0195`), and active entries whose declarations
have disappeared from the assembly being compiled (`SPO0196`). Retired field numbers are reserved across the entire
persistent hierarchy, including derived classes built in another project. Renaming an entity or a field keeps its recorded
identity when its ID or field number stays the same.

### Registry file format

`spo-ids.json` is `{"version":1,"records":[ ... ]}`, one record per line. A field record names its owner, its root, the
`rootAssembly` that declares that root, the number, the name, the status and the retirement day. The root assembly keeps two
assemblies that register a root of the same name apart, so a number retired in one is not read as reused in the other.

The `rootAssembly` key is optional, so a file written before it existed still loads (the version stays 1). A record without
it belongs to every root of that name, which is the old and stricter behaviour: its retired number stays reserved in each
assembly that has such a root. **Synchronize registry** and **Assign the next free field number** fill in the key where the
entity records name exactly one assembly for the root, and write it in every new field record. A record whose root two
assemblies register stays without it. An older build of the tools rejects a file that carries the key (unknown key, SPO0097),
so upgrade the tools of the whole team before committing a synchronized file.

Scaffolded entity records additionally carry the optional `tableSchema` and `tableName` strings together, identifying the physical table within the declaring assembly. The scaffolder reserves registered class names even if the table is outside the current catalog selection, so a newly added table cannot acquire its identity. Older entity records without the pair remain readable and are bound on an unambiguous regeneration. Older tool builds reject the new keys; use a compatible analyzer and tooling version for the solution before committing an upgraded registry.

Use **Assign the next free field number** for a missing, conflicting, reserved or retired field number. It also adds
`[SpoField]` to a mapped reference that has `[SpoAssociation]` and reports `SPO0052`. For example, an `Order.Customer`
reference without a field attribute can report `Add [SpoField(3)]` when 1 and 2 are already in use.
The diagnostic checks the compilation's hierarchy and registry. The IDE also checks linked files and the rest of the
solution before it assigns a number. Under a FrankenSPO-owned parent, application fields start at 1000.
**Fix all** can allocate across the solution in one operation. When the registry is present, the IDE saves the
entity declaration and its registry entry together.

Use **Synchronize registry** from a missing, retired, or stale registry diagnostic to record declarations and retire stale entries in the
projects that include that registry. The IDE writes field retirement dates in UTC and keeps each historical record in the
sorted file. A retired number or ID requires a fresh value from **Assign the next free field number** or **Assign a new
entity ID**. Rename a shared base whose `clr:` identity is retired. Registry edits require a Roslyn IDE that applies
additional-document changes. Command-line formatting tools may apply the source edit alone.

## Three base classes — Available

| Base class | Has | Delete |
|---|---|---|
| `SPOLiteObject<TKey>` | `Id` and change tracking | always a real `DELETE` |
| `SPOObject<TKey>` | plus created and modified times, "by" columns, soft delete, version | soft by default |
| `SPOBaseObject` | `SPOObject<Guid>`; the default | soft by default |

Every object has an `Id`, declared by `ISpoObject<TKey>`; `TKey` is `Guid`, `string`, `int` or `long`. There are no
plain classes and no `[SpoKey]`.

**Switches.** Soft delete and versioning are on by default on `SPOObject<TKey>`; `UseSoftDelete(false)` and
`UseVersioning(false)` switch them off for the model, `[SpoSoftDelete]` and `[SpoVersioning]` per class, and the class
wins. A switched-off feature leaves the model: no column, no filter, no check. Created and modified times cannot be
switched off; they are the audit floor.

**Setters of `Id` and system fields.** On `SPOObject<TKey>` and `SPOBaseObject`, `Id` and
the fields Frelis SPO fills get no public setter; a chosen key goes through `CreateObject<T>(key)`. On
`SPOLiteObject<TKey>` the application sets `Id`.

## Persistent properties

| Style | How | Status |
|---|---|---|
| `field` keyword or backing field (the usual style) | The setter calls `SetPropertyValue(nameof(X), ref field, value)` | Available |
| No backing field | `GetPropertyValue` / `SetPropertyValue` | Available |
| Delayed | `[SpoDelayed]` on a generated `partial` property: left out of the default select, loaded on first read | Experimental |

A `[SpoField]` setter that never calls `SetPropertyValue` is a build error (`SPO0042`). A plain single-column
value property that relies on a generated `partial` setter is a build error (`SPO0193`). See the
[tracking guide](../../site/tracking.md) for setter examples.

**Notifications.** Every entity raises `PropertyChanged` (Available). `PropertyChanging` and the `OnChanging` override
 are built and not yet declared. They notify; they do not veto. Rules belong in `OnSaving` with
`Reject` ([commit pipeline](commit-pipeline.md)).

**Alias properties — Experimental** (boolean conditions only). `[SpoAlias]` marks a computed, expression-bodied property that
can be used in queries. The generator translates its C# body; it must give the same value in memory and in SQL on
every provider, or it is a build or activation error.

## Lifecycle hooks — Available

Entities override `AfterConstruction` (new objects only, run by `CreateObject`), `OnChanged`, `OnSaving`,
`OnSavingServer`, `OnSaved`, `OnDeleting`, `OnDeleted`, `OnLoading` and `OnLoaded`. Each has a sync and an async form.
When and in which order they run is on the [commit pipeline](commit-pipeline.md) page; the user guide with the rules and the
tests behind them is `site/hooks.md`. The feature manifest lists `lifecycle_hooks` as tested.

## Names and stored formats — Available

- **Names**: one naming convention per model (`None`, `SnakeCase`, `LowerCase`); an explicit table
  name on `[SpoEntity]`; `[SpoColumn]` per property; base columns renamed model-wide or per class; an application
  table prefix and an entity prefix that stack. Every resulting name passes the identifier rules (SPO1003) and a
  collision check.
- **Stored formats**: each CLR type has one default stored form per provider, and
  `SpoStorageFormats` offers a small fixed set of alternatives for existing schemas (for example `Guid` as text,
  `DateTime` as UTC text, `decimal` as a scaled integer with `[SpoPrecision]`). A value the stored form cannot hold is
  rejected when saved, never rounded or converted silently.
- **Portable semantics**: empty string stays distinct from NULL, NULL ordering follows LINQ to Objects, string
  comparison is ordinal and case-sensitive on every provider.

## Indexes and string length

**Both are built: `[SpoIndex]` and `[SpoMaxLength]`.**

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

## Inheritance — Available, experimental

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
  its keyed write statements.

An existing integer type column can carry the hierarchy instead (Planned; see
[existing databases](existing-databases.md)).

## Complex value types — Available, experimental

An immutable value type marked `[SpoValueType]` (an address, a money amount) is stored as columns
`<property column>_<member column>` of its owner. A nullable value is null when all its columns are NULL, so a nullable
property needs a member that cannot be null (`SPO0089`). No nesting in the first version, and no references,
collections or sequential members (`SPO0088`). Changes are tracked per member column, so an update writes only the
changed member columns; the original value is the whole value. Members are columns in queries (`Where`, `OrderBy`,
`GroupBy`, `Select`), in `SpoFilter` and in `[SpoIndex]` (path `"ShipTo.City"`); a whole value compares for equality
and null and is projected by `Select`. The guide is [complex value types](../../site/value-types.md).

## Non-persistent classes — Experimental

`[SpoNonPersistent]` classes behave like entities (an `Id`, tracking, hooks, notifications) and are never stored. They
are left out of commit lists and audit. See nested and non-persistent ObjectSpaces on the
[ObjectSpace](objectspace.md) page.

## Built-in classes

| Class | Purpose | Status |
|---|---|---|
| `SpoFile`, `SpoImage` | [Files](files.md) | Experimental |
| Users, roles, rules | [Security and tenancy](security-and-tenancy.md) | Experimental (built-in sign-in is planned) |
| `SPOBaseView` | Read-only [views](query.md) | Experimental |

## Id tooling

The build-time duplicate check is Available. An optional committed registry `spo-ids.json`, code fixes
that insert a new entity id or the next free field number, and `dotnet new` templates are Planned.

## Not offered

Plain classes without a base class; composite keys in new models (only later, as a mapping for existing databases); per-class SQL overrides; JSON columns, runtime extension fields and per-property value converters
before `10.0.0`.
