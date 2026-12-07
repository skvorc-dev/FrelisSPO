# First steps

A small, complete program: two classes, one factory, and the everyday calls of an ObjectSpace. It runs on SQLite with no
setup; the same code runs on PostgreSQL or SQL Server with another `Use…` call.

> **In development.** There is no NuGet package yet: reference the projects from a clone of the
> [repository](https://github.com/skvorc-dev/FrelisSPO) (`src/Frelis.SPO.Core`, `src/Frelis.SPO.Provider.SQLite`, and
> `src/Frelis.SPO.Generators` as an analyzer), as [`samples/SpoExample.Console`](https://github.com/skvorc-dev/FrelisSPO/tree/main/samples/SpoExample.Console) does.

## 1. Business objects

A persistent class derives from an SPO base class and carries a stable id. Every stored property has a field number and a
setter that calls `SetPropertyValue`: that call stores the value and tells the ObjectSpace what changed.

```csharp
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

[SpoEntity("3c0a1f7e-5b2d-4e8a-9f61-7d2c4b8e0a15")]
public partial class Customer : SPOBaseObject
{
    private string name = "";
    private decimal credit;

    [SpoField(1)]
    public string Name
    {
        get => name;
        set => SetPropertyValue(nameof(Name), ref name, value);
    }

    [SpoField(2)]
    public decimal Credit
    {
        get => credit;
        set => SetPropertyValue(nameof(Credit), ref credit, value);
    }

    [SpoAssociation("Order-Customer")]
    public SpoCollection<Order> Orders => GetCollection<Order>(nameof(Orders));
}

[SpoEntity("f7229482-a255-4f5c-a164-75ff483f8ed3")]
public partial class Order : SPOBaseObject
{
    // The C# `field` keyword saves the backing field; the setter still calls SetPropertyValue.
    [SpoField(1), SpoAssociation("Order-Customer")]
    public Customer Customer { get => field; set => SetPropertyValue(nameof(Customer), ref field, value); } = null!;

    [SpoField(2)]
    public decimal Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
}

public sealed class ShopModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Customer.SpoMetadata, Order.SpoMetadata];
}
```

- The GUID in `[SpoEntity]` and the numbers in `[SpoField]` never change, even when you rename the class or a property.
- `Id` (a UUIDv7), `CreatedAt`, `ModifiedAt` and soft delete come from the base class.
- The source generator writes the metadata (`Customer.SpoMetadata`) at build time: no reflection at run time.
- A `[SpoField]` setter that does not call `SetPropertyValue` is a build error (SPO0042), so a change can never be lost silently.

## 2. One factory for the application

```csharp
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;

var definition = new SpoModelBuilder().AddModule<ShopModule>().Define();
await using var factory = SpoDataLayers.Create(d => d.Default(definition, o => o.UseSqlite("Data Source=shop.db")));
```

Create it once at startup and keep it. The tables are created on first use ([Migrations](migrations.md) covers a real schema
lifecycle, [Data layers](data-layers.md) several databases).

## 3. Create and save

```csharp
Guid adaId;
using (var space = factory.CreateObjectSpace())
{
    var ada = space.CreateObject<Customer>();
    ada.Name = "Ada Lovelace";
    ada.Credit = 1250m;

    var order = space.CreateObject<Order>();
    order.Customer = ada;
    order.Total = 99.90m;

    space.CommitChanges();   // one transaction: both rows or none
    adaId = ada.Id;
}
```

## 4. Load, change, save

```csharp
using (var space = factory.CreateObjectSpace())
{
    var ada = space.GetObjectByKey<Customer>(adaId)!;
    ada.Credit += 100m;
    space.CommitChanges();   // writes only the changed column
}
```

## 5. Query with LINQ

```csharp
using (var space = factory.CreateObjectSpace())
{
    var customers = space.Query<Customer>()
        .Where(c => c.Name.StartsWith("A"))
        .OrderBy(c => c.Name)
        .ToList();

    foreach (var customer in customers)
        Console.WriteLine($"{customer.Name}: {customer.Orders.Count} order(s)");
}
```

The filter and the sort run in the database. A query that cannot be translated is an error, never a silent evaluation in
memory: for example, SQLite stores a `decimal` as text, so filtering or sorting by `Credit` there is refused. See
[Querying](querying.md).

## 6. The same, asynchronously

```csharp
await using (var space = factory.CreateObjectSpace())
{
    var ada = await space.GetObjectByKeyAsync<Customer>(adaId);
    ada!.Name = "Augusta Ada King";
    await space.CommitChangesAsync();
}
```

Every database call has an `Async` form; in a browser (WebAssembly) only the async forms are allowed.

## Next

- [ObjectSpace](objectspace.md): the unit of work in detail.
- [Associations](associations.md), [Transactions and concurrency](transactions.md), [Lifecycle hooks](hooks.md).
- [Benchmarks](benchmarks.md): how fast this is against EF Core and Dapper.
