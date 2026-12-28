# Inheritance mapping

<!-- spo-feature: inheritance_mapping -->
Available since `0.1.0-alpha.4.1`. Current pre-release: `0.1.0-alpha.10`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

A persistent class may derive from another persistent class. The attribute `[SpoMapInheritance]` on every derived class decides where its fields are stored: as extra columns of an ancestor's table (`ParentTable`), or in a table of its own that is joined to the ancestor's table by `Id` (`OwnTable`). There is no default; a derived class without the attribute is the generator error `SPO0078`. Examples below are taken from the tests named under each one.

## Declare a hierarchy

```csharp
[SpoEntity("c6eb6cdf-d5c1-5dc5-84b3-3c5f47227bbf")]                                              // the root: one table with a type column
public abstract partial class HqDocument : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

[SpoEntity("d77dbb94-5098-5ce0-a3e7-9b5ffb3a8a34"), SpoMapInheritance(SpoInheritance.ParentTable)]   // Total is a column of the document table
public sealed partial class HqInvoice : HqDocument
{
    [SpoField(2)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
}

[SpoEntity("ba1dfcae-9249-5935-b502-f1de8b58139f"), SpoMapInheritance(SpoInheritance.OwnTable)]      // Reason is a column of the table HqCreditNote
public partial class HqCreditNote : HqDocument
{
    [SpoField(3), SpoMaxLength(40)] public string Reason { get => field; set => SetPropertyValue(nameof(Reason), ref field, value); } = "";
}

[SpoEntity("0f069091-24cd-5044-9b01-c2158236cd64"), SpoMapInheritance(SpoInheritance.ParentTable)]   // Share goes to the nearest ancestor with a table: HqCreditNote
public sealed partial class HqPartialCredit : HqCreditNote
{
    [SpoField(4)] public int Share { get => field; set => SetPropertyValue(nameof(Share), ref field, value); }
}
```

Source: `HierarchyQueryTests`.

- The root derives from one of the framework base classes (`SPOBaseObject`, `SPOObject<TKey>`, `SPOLiteObject<TKey>`), directly or through `[SpoBaseClass]` classes. The key type and the level (lite or full) are the root's for the whole hierarchy. Soft delete and versioning are set at the root; the attributes on a derived class are the generator error `SPO0079`.
- A root may be abstract: it is queried, never created.
- `[SpoTypeName("…")]` sets the readable name that is written to the `spo_types` table; it defaults to the class name.
- A class with `[SpoBaseClass]` is an abstract, non-generic class between a framework base class and the roots. It holds shared fields and has no table; it cannot be queried. The rules are `SPO0082` to `SPO0084`.

## Field numbers

Field numbers are unique across the whole hierarchy, the fields of `[SpoBaseClass]` classes included. The generator checks this inside one compilation and against a parent that comes from another assembly (`SPO0080`). If a parent is rebuilt with other fields and the derived assembly is not, opening the model fails with a typed error that names both classes; rebuild the derived assembly. The built-in classes that applications may extend reserve the numbers 1 to 999: a number below 1000 on a class under one of them is the warning `SPO0085`.

Source: `HierarchyDiagnosticTests`, `HierarchyGenerationTests`, `HierarchySchemaTests`.

## The tables

- One table per root. When the model has a derived class, the root table has the type column `spo_type`: the class's entity id, never null, indexed. A root without derived classes has no type column and its SQL is unchanged.
- `ParentTable`: the columns of the derived class are added to the table of the nearest ancestor that has a table. They are nullable in the database (rows of other classes have no value for them); a non-nullable property is enforced when the object is saved and when it is read. A null where a class requires a value is a typed error, never a default.
- `OwnTable`: a table named after the class, with the key `Id` and a foreign key to the nearest ancestor's table. The system columns (times, "by", soft delete, version) are only on the root row. In tenant and company mode the hidden columns are on every table, own tables included.
- Two classes that map one column name in a table are refused when the model is built.
- The system table `spo_types` lists every class of the model with its id, name, class and root. It takes the model's table prefix. Rows are only added or updated, never deleted, so two models on one database keep each other's rows. `CheckOnly` names a missing or different row and changes nothing.

Source: `HierarchySchemaTests`, `TypeTableTests`.

## Save and load

- An insert writes the root row first, with the type written by Frelis SPO, then each own table from the top of the chain down. An update always writes the root row (version and stamp) and then the own tables that changed. A hard delete (a lite class, soft delete off, or a purge) removes the own tables bottom-up and then the root row; a version conflict on the root row writes nothing. Soft delete touches the root row only. The type of a saved object cannot change.
- A load reads `spo_type` first and creates the object of that class. `GetObjectByKey<Base>(id)` returns the derived instance; `GetObjectByKey<Derived>(id)` for a row of another class returns null. The identity map is keyed by the root and the `Id`. A row whose type the model does not know is a typed error on a query and on a key read.
- Load hooks run once per object, with the hooks of the concrete class.

Source: `HierarchySaveTests`, `HierarchyLoadTests`.

## Queries

```csharp
space.Query<HqDocument>().OrderBy(d => d.Number).ToList();       // each row as its own class
space.Query<HqDocument>().OfType<HqInvoice>().Where(i => i.Total > 100).ToList();
space.Query<HqDocument>().Where(d => d is HqInvoice || d.Number == "R-1").ToList();
```

- A query over a derived class returns that class and its descendants. It has a condition `spo_type IN (…)` also when the model knows no sibling, because another model may write sibling rows into the same table. The type values are rendered by the dialect from the entity id in the metadata, never from input.
- `OfType<T>()` and `x is T` are the same condition. A type outside the hierarchy is a typed error. A cast such as `((HqInvoice)d).Total` is allowed after `OfType<HqInvoice>()` only; elsewhere it is `SPO1013` naming the member.
- `Where`, `OrderBy`, `Select`, `GroupBy` and aggregates may use the fields of the queried class and its ancestors, wherever they are stored.
- Joins are added only for own tables whose columns the query needs. **Limit:** loading a base type joins every own table of its descendants, so a wide hierarchy with many own-table classes should use parent tables, or query the concrete classes.

Source: `HierarchyQueryTests`, `HierarchyTypeFilterTests`.

## Associations

A reference to a base class holds the root's `Id` and loads the derived instance (lazy, batched, `Include`, `Load`). A reference typed to a derived class that finds a row of another class is `SPO1191`, never a wrongly typed object. Collections over a base class load every class in one statement per table family. Aggregated cascades, the delete guard and many-to-many links work on the root and the key.

Source: `HierarchyAssociationTests`.

## Filters, bulk statements and other features

- A query filter or global filter declared for a class applies to it and its descendants; one declared on a derived class restricts only that class's rows.
- `ExecuteUpdate` and `ExecuteDelete` (purge included) run on a hierarchy with the type condition, one statement per changed table, and own tables deleted before the root. A statement that would select different rows in a later table (an assignment that reads a field of another table, a delete whose filter reads an own-table field) is `SPO1190`, before any SQL.
- `GetForUpdate` locks the root row. A number series belongs to the declaring class and its descendants share it. A server change entry names the concrete class. Tenant and company columns are on own tables; `[SpoCompanyOwned]` is set at the root (`SPO1192` for hand-written metadata that differs).

Keyed updates and deletes apply the concrete class's filter chain, including own-table conditions; keyed locks also respect the hierarchy read filter. A filtered row yields the ordinary missing-row or concurrency result. `CompanyHierarchyKeyedWriteFilterTests` exercises root and own-column updates, deletes, and root and derived locks in company mode with and without tenant mode.

Source: `HierarchyFilterTests`, `HierarchyBulkTests`, `HierarchyWiringTests`, `HierarchyCounterTests`, `HierarchyVariantTests`.

## Migrations

The first derived class of a root with rows adds `spo_type` with the root's entity id as the default of the existing rows, so they read back as the root class. A derived class's columns or own table belong to that class's migration stream, recorded against the ancestor's table, and `CheckOnly` of the ancestor's stream does not report them as extra. Replaying the migrations equals creating the schema.

Source: `HierarchyMigrationTests`.

## Not supported yet

- Changing an object's class after it was saved, and switching a class between `ParentTable` and `OwnTable` on an existing database (`CheckOnly` names the difference; no migration for it).
- Generic persistent classes.
- Arbitrary discriminator formats are unavailable. [Existing integer hierarchy type columns](existing-databases.md#existing-integer-hierarchy-type-columns) can be mapped to an existing type table.
