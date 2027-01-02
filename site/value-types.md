# Complex value types

<!-- spo-feature: complex_value_types -->
Available since `0.1.0-alpha.4.1`. Current pre-release: `0.1.0-alpha.11`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

A complex value type is a small immutable type, such as an address or a position, that an entity holds as one property and the database stores as several columns of the entity's own table. It has no `Id`, no table and no identity. Examples below are taken from the tests named under each one.

## Declare a value type

A value type is a `readonly record struct` or a sealed `record` class marked `[SpoValueType]`. Each stored member carries `[SpoField(n)]` with a number from 1 to 999 that is unique inside the type and never reused; a record class declares its members with `init` setters.

```csharp
[SpoValueType]
public readonly record struct VtAddress(
    [property: SpoField(1), SpoMaxLength(60)] string Street,
    [property: SpoField(2)] string City,
    [property: SpoField(3)] string? Note);

[SpoValueType]
public sealed record VtGeo
{
    [SpoField(1)] public double Lat { get; init; }
    [SpoField(2), SpoColumn("Longitude")] public double Lon { get; init; }
}

[SpoEntity("1a68da8f-a1d3-5c34-b0b1-51509d889597")]
public partial class VtCustomer : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)]
    public VtAddress ShipTo
    {
        get => field;
        set => SetPropertyValue(nameof(ShipTo), ref field, value);
    }
    [SpoField(3), SpoColumn("Bill")] public VtAddress? BillTo { get => field; set => SetPropertyValue(ref field, value); }
    [SpoField(4)] public VtGeo? Place { get => field; set => SetPropertyValue(ref field, value); }
}
```

Use the same field-backed `SetPropertyValue` call as for a scalar property. The setter tracks each mapped member independently. You can also pass an explicit backing field by reference. If you have an older generated `partial` property, remove `partial` and add the accessors shown above. A plain auto-property also produces `SPO0193`.

Source: `ValueTypeSchemaTests`.

- The columns are `<property column>_<member column>` by the naming convention: `ShipTo_Street`, `ShipTo_City`, `ShipTo_Note`. `[SpoColumn]` on the property sets the prefix (`Bill_Street`), and on a member sets its column name (`Place_Longitude`).
- The same value type may be used by several properties and several entities. `[SpoMaxLength]` and `[SpoPrecision]` on a member apply to its column.
- A nullable property (`VtAddress?`) makes every member column nullable. It reads as null when **all** its member columns are NULL, and it is stored as all NULL when it is null. So a nullable property needs a type with at least one member that cannot be null; otherwise the generator reports `SPO0089`.
- Not allowed in this version: a reference, a collection, another value type, a sequential field or a key member inside a value type (`SPO0088`); a type that is not a `readonly record struct` or sealed record, has no member, or a member with a bad number or a setter that is not `init` (`SPO0087`). A collection of value types and storing a value type as JSON are not available.

A bad member number in a referenced assembly is reported on the owning property (`SPO0087`); fix the member in that assembly. The code fix offers a number only for a member declared in source, so the owning field number stays intact.

## Read, write and track

An insert writes every member column. A change is tracked per member: setting the property to an equal value is no change, and changing one member marks only that member's column, so the update statement sets that one column.

```csharp
customer.ShipTo = customer.ShipTo with { City = "Rijeka" };   // UPDATE "VtCustomer" SET "ShipTo_City" = $p0 WHERE "Id" = $p1
```

- `GetOriginalValue(customer, nameof(VtCustomer.ShipTo))` returns the whole value as it was loaded. `SpoSavingContext.ChangedProperties` lists the property once, however many members changed.
- Setting a value back to the original keeps the change, like any property; the commit then writes the same value.
- A rollback restores the whole value. Setting a nullable value to null writes all its columns as NULL, and setting it back writes the values.
- A value type on a class of an [inheritance](inheritance.md) hierarchy works for a parent-table class and for an own-table class.

Source: `ValueTypeTests`, `ValueTypeTrackingTests` (Tests.Unit), `ValueTypeHierarchyTests`. The statement is the golden file `value-types.sql` of each provider.

## Query a member

A member is its owner's column, in `Where`, `OrderBy`, `GroupBy` and `Select`, in LINQ and in `SpoFilter`:

```csharp
space.Query<VtCustomer>().Where(c => c.ShipTo.City == "Zagreb").OrderBy(c => c.ShipTo.Street).ToList();
space.Query<VtCustomer>().GroupBy(c => c.ShipTo.City).Select(g => new { City = g.Key, Count = g.Count() }).ToList();
space.Query<VtCustomer>().Select(c => new { c.Name, c.ShipTo.Street }).ToList();
SpoFilter.Parse<VtCustomer>("ShipTo.City eq 'Zagreb' and ShipTo.Note eq null");
space.Query<VtCustomer>().OrderBy("ShipTo.City, Name");
```

A member of a nullable value is read as `c.BillTo!.Value.City`. The whole value works in a few forms:

- `c.ShipTo == value` and `!=` compare all member columns, with C# null semantics (a member that is null in the value matches a NULL column).
- `c.BillTo == null`, `!= null` and `c.BillTo.HasValue` test all member columns: null means every member column is NULL.
- `Select(c => c.ShipTo)` builds the value (a nullable one is null when all its columns are).

Anything else with a whole value (`OrderBy(c => c.ShipTo)`, `GroupBy` on it, an ordering comparison, `FindObject`) is refused with `SPO1013` naming the property: it has no single column. Text in a member is always a parameter; `Contains`, `StartsWith` and `EndsWith` escape the LIKE characters.

Source: `ValueTypeQueryTests` (member filter, sort, group, projection, whole value, null test, filter forms, hostile text).

## Declared indexes

A `[SpoIndex]` names a member by its path as a string, `"ShipTo.City"`; the generator checks both names (`SPO0055`, `SPO0056`). It is the index on that member's column.

```csharp
[SpoIndex(nameof(Name), "ShipTo.City", Name = "ix_vt_located_name_city")]
[SpoIndex("ShipTo.Street", "ShipTo.City", Unique = true, Name = "ux_vt_located_street_city")]
public partial class VtCustomer;
```

A unique violation names the index and its columns, never a value. Source: `ValueTypeIndexTests`.

## Migrations

The migration snapshot names a member column by the owner's field number and the member's field number, so renaming the property, the member or the value type is a column rename, not a drop and add. A new member adds a column to every table that holds the value type. `CheckOnly` names a missing member column. Source: `ValueTypeSchemaTests`.
