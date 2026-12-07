# Associations

**Status: tested** on SQLite and PostgreSQL, with the SQL Server wrappers in place (step F5c, D-83). Built: declaring by
association name, the reference property as the stored field, live collections, lazy and batched loading with a strict mode,
aggregated children, many-to-many through a generated link table, the guard in front of a real delete, and cycles with an
optional reference. User guide: [site/associations.md](../../site/associations.md). Step file:
P1-F5c.

## Purpose

States how entities refer to each other, how related objects are loaded, changed, saved and deleted, so that every later
step builds on one design. Decisions: D-63 (foreign keys, save order, soft delete on loads), D-66 (one-to-one), D-83 (the
association model of step F5c), D-147 (what a load hook may read). Related: [keys](keys.md), [tracking](tracking.md),
[entity model](entity-model.md) (hooks).

Goals, in order: no reflection on the mapping path (metadata and accessors come from the generator); one stored truth per
link; the same behaviour on every provider (one conformance suite); no N+1 by default; works on a schema the application
owns (`CheckOnly`).

## Declaring

| Attribute | On | Meaning |
|---|---|---|
| `[SpoAssociation("name")]` | a reference property, or a `SpoCollection<T>` property | One end of the association `name`. Ends with one name are paired. `Unique = true` on a reference makes it one-to-one |
| `[SpoKeyOf(nameof(Reference))]` | a get-only property of the target's key type | A read-only view of the key the reference stores |
| `[SpoAggregated]` | next to `[SpoAssociation]` | The other side belongs to this object |

```csharp
public partial class Invoice : SPOBaseObject
{
    [SpoField(1), SpoAssociation("Invoice-Customer")] public partial Customer Customer { get; set; }

    [SpoKeyOf(nameof(Customer))] public partial Guid CustomerId { get; }

    [SpoAssociation("Line-Invoice"), SpoAggregated] public partial SpoCollection<InvoiceLine> Lines { get; }
}
```

**The reference property is the stored field.** It has a field number like any persistent property; its column holds the
target's `Id` and is named after the property by the naming convention (`[SpoColumn]` overrides it). The column has the
target's key type and the nullability of the property. There is no second property that could disagree with it; `[SpoKeyOf]`
only reads.

**Pairing rules.** A reference without a collection is allowed. A collection needs its other end on its target class: the
reference with the same name, or a collection with the same name (many-to-many). A class may hold both ends of an
association with itself when one of them is a reference (a tree). One-to-one is a `Unique` reference whose other end, if any,
is a collection with at most one item or a second reference.

**Where the rules are checked.** At build time by the generator (`SPO0029`, `SPO0032`, `SPO0048` to `SPO0053`: wrong types, a
collection without its other end, two ends of one name in one class, an invalid key property); at activation by the model
(`SPO1107`: the ends of a name do not pair across the classes that are registered; `SPO1038`: a cycle of only required
references; `SPO1109`: the two classes of a many-to-many association come from different modules).

**Metadata.** Each end is an `AssociationMetadata` of its entity: kind (reference or collection), association name, target
class and entity ID, the field number of the reference that stores the link (empty for many-to-many), `IsUnique`,
`IsAggregated`, and generated delegates to read, set and test "is loaded". The stored key of a reference is an ordinary
`PropertyMetadata`, so change tracking, the row readers and writers and the schema treat it like any column.

## Schema

- **Reference column:** a foreign key to the target's `Id` without `ON DELETE`, and a plain index (`ix_<table>_<column>`) so
  the rows that refer to a target are found without a scan. A `Unique` reference gets a unique index instead
  (`ux_<table>_<column>`); on a class with soft delete it covers only the rows that are not soft-deleted, so a soft-deleted
  dependent does not block a new one (card P1.F8.2a).
- **Link table** of a many-to-many association: named from the model's table prefix and the association name (what is not a
  letter, a digit or an underscore is dropped); two columns named after the classes, each with the key type of its class; the
  pair is the primary key; one foreign key per column; an index on the second column. The class whose name sorts first holds
  the first column. Link tables follow the entity tables.
- **Snapshot:** a reference is recorded by its field number and its target's entity ID, an index by field numbers (one with a condition also by
  its uniqueness and its terms), a link table by its association name. Sections that a model does not use are not written, so its hash does not change.
- **`CheckOnly`** asks for the reference column, for the link table and for the indexes above, by name and shape (columns,
  order, uniqueness, condition; D-130, card P1.F8.2a). It requires no foreign key, and Frelis SPO adds nothing to a table it
  did not create.

## In memory

A reference is stored inside its object as the key plus, when it is known, the target object. Reading the key never loads.
`SpoCollection<T>` is one instance per owner and association: the in-memory view of the references that point at the owner.

- `Add`, `Remove` and an assignment of the reference are one change of the stored field: tracked like any property change,
  with `OnChanging`, `OnChanged` and `PropertyChanged` for the reference property, and both ends in step at once.
- On a collection that is not loaded, `Add` and `Remove` assign and clear the reference without loading; the load then shows
  the rows plus what joined and minus what left.
- The collection of an object that was never saved is loaded and empty.
- `CollectionChanged` is raised for every object that joins or leaves a loaded collection, and a reset when a load replaces
  the content or the collection is unloaded.
- The ObjectSpace keeps loaded collections right when it changes what an object is: `Rollback`, `ReloadObject`, `Refresh`,
  `Restore`, a committed delete and an object that leaves the ObjectSpace.
- **Many-to-many** has no reference. `Add` and `Remove` on either end change both loaded collections and are kept in the
  ObjectSpace's set of pending link changes, keyed by the association and the two objects. A pair that is added and then
  removed, or removed and then added, is no change. They load the collection first: only the rows say whether a link exists.

## Loading

**One keyed-load path.** "The targets of association A for these owners" is the only code that reads related rows:
`Include`, `ThenInclude`, `Load`, `LoadAsync`, lazy reads, batched reads and the loads Frelis SPO runs itself. One statement per
association path and chunk of keys (`WHERE key IN (…)`, split under the provider's parameter limit and padded to a bucket of
1, 2, 4 … 64 keys, then steps of 128, on SQLite and SQL Server, so a list of any length is one of a few statement texts; one array
parameter on PostgreSQL), through the identity map: a tracked instance wins with its values, and a child belongs to the owner its
reference names in memory. A many-to-many load is the same path with a join to the link table. From step F10 the filter
pipeline sits on this path, so tenant, company and row restrictions cover every load
([security and tenancy](security-and-tenancy.md)).

**Lazy by default.** Reading a reference or a collection that is not loaded loads it: a sync database call of the object's
ObjectSpace, under the busy guard like any call. `SpoCollection<T>.LoadAsync` and `LoadAsync` of the ObjectSpace are the
async forms.

**Load groups.** The objects one query, one `Include` level, one `Load` or one batched load returned together form a group.
The first read of a property loads it for its owner; the read of the same property of a second object of the group loads it
for every object of the group that still lacks it, in one keyed query. Command counts for a loop over a list: 1, 1, 0, 0, …
An object belongs to the list of the most recent load that returned it. An identity-map hit of `GetObjectByKey` changes
nothing; an object that a call returned on its own (`GetObjectByKey` from the database, `First`, `Single`, `FindObject`,
`ReloadObject`) is in no list. An object that leaves the ObjectSpace or is marked for delete leaves its group; `Rollback`,
`Refresh` and `Dispose` end all groups. A group is one small object with one place per member; it lets go of its list once
every reference and collection of the class was batched.

**Strict mode.** `SpoModelBuilder.UseExplicitLoading()`: reading what is not loaded is `SPO1033`; `Include`, `Load` and
`LoadAsync` load. The loads Frelis SPO runs itself are not subject to it.

**Where a read never loads** (`SPO1033` in both modes): a read-only object, an object made with `new`, and an object whose
ObjectSpace was disposed.

**From hooks** (D-147). `OnLoaded` and `ObjectLoaded` run once the rows of a statement are read (every `OnLoading` first,
then every `OnLoaded`, in row order), so they may read through the ObjectSpace; a read from `OnLoading` is `SPO1085`. A lazy
read from `OnSaving`, `ObjectSaving` and the other hooks that may read is allowed; from `OnSavingServer` it runs inside the
commit's transaction.

**Browser.** A lazy read is a sync database call: in a single-threaded browser host it is `SPO1091`, which names the async
form.

**Soft delete on loads** (D-63). A reference loads its target also when the target is soft-deleted: a reference that read as
null would look like a broken row. A collection hides soft-deleted children unless the query used `IncludeDeleted()`.

## Queries

- `x.Reference == entity`, `x.Reference.Id == key` and `x.KeyProperty == key` are one comparison on the reference column;
  `== null` is an `IS NULL` check. `OrderBy`, `GroupBy` and `Select` take the key forms. Nothing is joined and nothing is
  loaded.
- `Query(parent, x => x.Collection)` is an `IQueryable` of the children restricted to the parent: it composes and runs in
  SQL, and loads nothing into the collection.
- A `Join` on keys into a read-only shape works with or without a declared association.
- Not yet: a field of the target other than its key, and conditions over children (card P1.F18.11).

## Saving

- **Order** (D-63): a target is written before the rows that refer to it, and referring rows are deleted before their
  target. Unrelated rows keep their order.
- **Cycles:** two new objects may refer to each other when at least one of the references is optional. The rows of a cycle
  are inserted last, ordered by their required references; an optional reference to a row that is inserted later is left
  empty by the insert and set by one `UPDATE` in the same transaction, as a system write (no version step, no modified
  stamp). A cycle of only required references is `SPO1038` at activation.
- **Link rows:** behind the inserts and updates, removed links are deleted and added links inserted; the link rows of an
  object whose row goes are deleted in front of it.
- A commit that fails writes nothing and keeps every change pending, the pending links and the delete marks of owned
  objects included.

## Deleting

- **A delete never clears a reference.** A soft-deleted target stays readable through every reference to it.
- **The guard.** A row that goes for good (a class without soft delete, or a purge) must not be referred to by a row that
  stays. The tracked objects are asked before the transaction; the database is asked inside it, in front of the row's
  `DELETE`, with one statement over every association that refers to the class, so it sees what the commit already wrote.
  A hit is `SpoReferencedObjectException` (`SPO1110`) with the referring classes and up to five keys each, never values,
  and the commit is rolled back. Soft-deleted referrers count. Aggregated children and link rows are not asked for: they go
  first. The guard gives a readable error; the foreign key is the protection against a concurrent insert, so on an adopted
  schema without foreign keys that race is a documented limit.
- **Aggregated children.** A commit that deletes, purges or restores an owner does the same to what it owns, level by
  level, before the saving hooks run, so every owned object gets its own hooks and is written in the same transaction. A
  soft-deleted owner deletes its live owned objects (a soft delete where the class has it, a real delete where it has
  none); an owner whose row goes takes every owned row with it; a restored owner restores the owned objects whose `DeletedAt`
  equals its own, which a commit guarantees for what it deleted together. The commit reads what it needs with one keyed
  query per aggregated association, in strict mode too. `Remove` on an aggregated collection deletes the child; a move to
  another owner deletes nothing.
- **Many-to-many.** A soft-deleted end keeps its link rows and is hidden from the other side until it is restored. A link
  row never blocks a delete.

## Security

Key values are always parameters, also in key lists and in the guard statement. Table and column names, the link table
included, come from validated metadata through `SqlIdentifier`; an association name is an identifier only after it passed
the same check. The conformance suites carry the injection cases (hostile string keys in key lists and in reference
comparisons). The exception of the guard names classes and keys, never values.

## What later steps add

Child ObjectSpaces, with their collections, links and owned objects (step F5b); files as
owned rows (step F5d); delayed and alias properties and the repeated-statement warning (step F5e); tenant, company and row
filters on the keyed-load path and on link tables (step F10); conditions over children in queries (card P1.F18.11); existing
link tables with a chosen name (step F20).

## Not in scope

`ON DELETE` actions in created schemas, composite keys in associations, a many-to-many association of a class with itself, a
generated link table with extra columns (declare a class with two references), cross-database references.
