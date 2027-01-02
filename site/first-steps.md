# First steps

This example uses two entity classes, one factory and a SQLite database created on first use. Put the classes and module in `ShopModel.cs`. Use the blocks in steps 2 through 5 in `Program.cs`, in order. The same model works with PostgreSQL and SQL Server.

> **In development.** There is no NuGet.org package yet. Use the packages from a GitHub pre-release or a local feed. For a project-reference setup with the source generator, see [`samples/SpoExample.Console`](https://github.com/skvorc-dev/FrelisSPO/tree/main/samples/SpoExample.Console).

## Start with a template

The templates are available since `0.1.0-alpha.7`. Download the `.nupkg` files from the
[0.1.0-alpha.11 release page](https://github.com/skvorc-dev/FrelisSPO/releases/tag/v0.1.0-alpha.11) into `frelis-packages`.
Run the commands below from its parent directory, outside the repository checkout. Use matching template and library
package versions if you are working from a different release or a local pack.

Save this as `nuget.config` next to the `frelis-packages` folder. Every project below that directory then finds the packages:

```xml
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    <add key="frelis" value="./frelis-packages" />
  </packageSources>
</configuration>
```

```bash
dotnet new install ./frelis-packages/Frelis.SPO.Templates.0.1.0-alpha.11.nupkg
dotnet new spo-app -n Notes
dotnet run --project Notes
```

The app saves a `TextNote` and reads it back from `Notes.db` in the working directory. It includes a module and a
`spo-ids.json` registry configured to treat registry diagnostics as errors. Any project name works except
`TextNote`, the name of the example entity.

In an existing project that references Core, `dotnet new spo-entity -n Tag` adds a partial entity with one tracked
field. Use `--base base|lite|full` and `--key guid|string|int|long` to choose its base and key.
The default is `SPOBaseObject` with a Guid key. The `base` choice with another key uses `SPOObject<TKey>`. The template
engine assigns a random entity GUID. The **Assign a new entity ID** code fix creates a GUID with a timestamp. When a
project includes a registry, as the template app does, the build reports `SPO0194` until the new entity is in `spo-ids.json`: use
**Synchronize registry** on that diagnostic in your IDE. [Entity IDs and field numbers](tooling.md#keep-entity-ids-and-field-numbers)
describes the file and the `SpoIdRegistry` modes for work without an IDE. Pass `--namespace Notes` to put
the class in a namespace.

`dotnet new spo-module -n Sales` writes `SalesModule.cs`, also with `--namespace` if you want one. List the model's entity
metadata in the module, and register it with `SpoModelBuilder.AddModule<T>()`.

## Start from a console project

If you are building the example without the template, create a .NET 10 console project outside the repository. Add both library packages at the same version from your local feed, with the `nuget.config` above in the parent directory. Core includes the source generator.

```bash
dotnet new console -n Shop -f net10.0
cd Shop
dotnet add package Frelis.SPO.Core --version 0.1.0-alpha.11
dotnet add package Frelis.SPO.Provider.SQLite --version 0.1.0-alpha.11
```

Use the version in your feed if it differs from the example. Replace the generated `Program.cs` with steps 2 through 5, then run `dotnet run`.

To use [PostgreSQL](postgresql.md#setup-with-an-npgsqldatasource), install `Frelis.SPO.Provider.PostgreSQL` in place of the SQLite provider and
use `o.UsePostgreSql(connectionString)` in step 2. Import `Frelis.SPO.Provider.PostgreSQL`.

To use [SQL Server](sql-server.md#the-database-frelis-spo-needs), install `Frelis.SPO.Provider.SqlServer`, import
`Frelis.SPO.Provider.SqlServer` and use `o.UseSqlServer(connectionString)` in step 2. Before the first run, prepare
the database with the binary collation `Latin1_General_100_BIN2`, both snapshot settings enabled and compatibility
level 160 or higher. The [database setup statements](sql-server.md#creating-the-database) show how to create it.
The two decimal properties below already declare precision and scale, which SQL Server requires.

## 1. Business objects

A persistent class derives from an SPO base class and carries a stable id. Every stored property has a field number and a
setter that calls `SetPropertyValue`: that call stores the value and tells the ObjectSpace what changed.

```csharp
using System.Collections.Generic;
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

    [SpoField(2), SpoPrecision(12, 2)]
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
    private Customer customer = null!;

    [SpoField(1), SpoAssociation("Order-Customer")]
    public Customer Customer { get => customer; set => SetPropertyValue(nameof(Customer), ref customer, value); }

    [SpoField(2), SpoPrecision(12, 2)]
    public decimal Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
}

public sealed class ShopModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Customer.SpoMetadata, Order.SpoMetadata];
}
```

- The GUID in `[SpoEntity]` and the numbers in `[SpoField]` never change, even when you rename the class or a property.
- `Id` (a UUIDv7), `CreatedAt`, `ModifiedAt` and soft delete come from the base class.
- `Total` uses the C# 14 `field` keyword and the other properties a named field only to show both forms, which work the same.
- The classes are in no namespace, so `Program.cs` needs no `using` for them; if you add a namespace, add that `using` to `Program.cs`.
- The source generator writes the metadata (`Customer.SpoMetadata`) at build time: no reflection at run time.
- A `[SpoField]` setter that does not call `SetPropertyValue` is a build error (SPO0042), so a change can never be lost silently.

## 2. One factory for the application

```csharp
using System;
using System.Linq;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;

var definition = new SpoModelBuilder().AddModule<ShopModule>().Define();
await using var factory = SpoDataLayers.Create(d => d.Default(definition, o => o.UseSqlite("Data Source=shop.db")));
```

Create the factory once at startup and dispose it when the application stops. With the default schema mode, the tables are created on first use ([Migrations](migrations.md) covers a real schema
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
    space.CommitChanges();   // saves Credit and updates the row version and modification stamps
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

On a new `shop.db`, `dotnet run` prints:

```text
Ada Lovelace: 1 order(s)
```

Each later run on the same file adds a customer and prints one more line.

The filter and the sort run in the database. A query that cannot be translated is an error, never a silent evaluation in
memory: for example, SQLite stores a `decimal` as text, so filtering or sorting by `Credit` there is refused. See
[Querying](querying.md).

## 6. The same, asynchronously

Append this block to `Program.cs`. It uses `factory` and `adaId` from the preceding example. Each run inserts a new customer and order into `shop.db`. To see the output from one customer, append this step before the first run or use a new database file.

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
