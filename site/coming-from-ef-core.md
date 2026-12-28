# Coming from EF Core

<!-- spo-feature: objectspace_crud, source_generated_metadata, change_tracking, associations, schema_migrations, raw_sql_read, security_rules -->
Available since `0.1.0-alpha.1`. Current pre-release: `0.1.0-alpha.10`.

Keep the unit-of-work pattern. Open an ObjectSpace for one business operation, load or create the objects it owns, and commit and dispose it when the operation is complete. Keep the ObjectSpace factory for the application lifetime. The examples below use SQLite and separate databases.

## Concept map

| EF Core | Frelis SPO |
| --- | --- |
| `DbContext` and `DbSet<T>` | `ISpoObjectSpace` and `space.Query<T>()`. Register entity metadata in a module and open each ObjectSpace from an application-wide factory. |
| `context.Add`, `Find`, and `SaveChanges` | `space.CreateObject<T>()`, `space.GetObjectByKey<T>()`, and `space.CommitChanges()`. Create a persistent object in the ObjectSpace that will save it. A commit returns a `SpoCommitResult`. |
| Tracked entity queries and `AsNoTracking()` | Queries track entities by default. `.ReadOnly()` returns untracked objects that cannot be edited or lazy-loaded. Query tracked entities for edits. |
| Navigation properties and `Include` | Declare both ends of an association with `[SpoAssociation]`. Use `Include` in a query or `Load` after it. Each included path is loaded by a keyed query. Use `UseExplicitLoading()` on the model when navigation access should require a load. |
| Migration classes, model snapshot and `Migrate` | `SpoMigrationScaffolder` compares metadata with a committed snapshot and produces a migration class, the provider SQL and an updated snapshot. Register migrations for the data layer and apply them with `Migrate` or `MigrateAsync`. |
| `Database.SqlQuery<T>()` for scalars or unmapped results | `space.SqlQuery<T>()` for scalars and generated `[SpoSqlResult]` shapes. Bind values through the interpolated overload. Use `SpoSql` to render identifiers. |

## Create, load and edit a customer

Each example writes a customer and an order in one unit of work. A second unit loads the customer and its orders, edits the customer name and commits again. The EF Core example initializes a disposable database with `EnsureCreated`. See the migration section for a deployment database. [EF Core DbContext lifetime](https://learn.microsoft.com/en-us/ef/core/dbcontext-configuration/), [EF Core tracking](https://learn.microsoft.com/en-us/ef/core/querying/tracking), [EF Core eager loading](https://learn.microsoft.com/en-us/ef/core/querying/related-data/eager)

### EF Core

```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.EntityFrameworkCore;

var options = new DbContextOptionsBuilder<ShopContext>()
    .UseSqlite("Data Source=ef-shop.db").Options;
Guid id;
using (var db = new ShopContext(options))
{
    db.Database.EnsureCreated();
    var customer = new EfCustomer { Name = "Ada" };
    customer.Orders.Add(new EfOrder { Number = "A-100" });
    db.Customers.Add(customer);
    db.SaveChanges();
    id = customer.Id;
}

using (var db = new ShopContext(options))
{
    var customer = db.Customers.Include(c => c.Orders).Single(c => c.Id == id);
    Console.WriteLine(customer.Orders.Count);
    customer.Name = "Ada Lovelace";
    db.SaveChanges();
}

public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<EfCustomer> Customers => Set<EfCustomer>();
}

public sealed class EfCustomer
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public List<EfOrder> Orders { get; } = [];
}

public sealed class EfOrder
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public EfCustomer Customer { get; set; } = null!;
    public string Number { get; set; } = "";
}
```

### Frelis SPO

```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SQLite;

var definition = new SpoModelBuilder().AddModule<ShopModule>().Define();
using var factory = SpoDataLayers.Create(layers => layers.Default(definition,
    options => options.UseSqlite("Data Source=spo-shop.db")));
Guid id;
using (var space = factory.CreateObjectSpace())
{
    var customer = space.CreateObject<SpoCustomer>();
    customer.Name = "Ada";
    var order = space.CreateObject<SpoOrder>();
    order.Number = "A-100";
    order.Customer = customer;
    space.CommitChanges();
    id = customer.Id;
}

using (var space = factory.CreateObjectSpace())
{
    var customer = space.Query<SpoCustomer>().Include(c => c.Orders).Single(c => c.Id == id);
    Console.WriteLine(customer.Orders.Count);
    customer.Name = "Ada Lovelace";
    space.CommitChanges();
}

[SpoEntity("a9840682-9cdf-441a-829b-e42cca1fc334", Table = "customers")]
public partial class SpoCustomer : SPOBaseObject
{
    [SpoField(1), SpoColumn("name")]
    public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("ShopCustomerOrders")]
    public partial SpoCollection<SpoOrder> Orders { get; }
}

[SpoEntity("9931ebe5-126e-470f-83d6-eeecbe825484", Table = "orders")]
public partial class SpoOrder : SPOBaseObject
{
    [SpoField(1)]
    public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";

    [SpoField(2), SpoAssociation("ShopCustomerOrders")]
    public partial SpoCustomer Customer { get; set; }
}

public sealed class ShopModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SpoCustomer.SpoMetadata, SpoOrder.SpoMetadata];
}
```

### Why the Frelis SPO model looks different

- **Base classes and stable IDs.** The base class and `SetPropertyValue` tell the ObjectSpace which fields changed, so a commit can write just those fields. The generator uses the stable `[SpoEntity]` ID and `[SpoField]` numbers for metadata and for matching a model across a rename. Keep them when you rename a class or property. [Change tracking](tracking.md)
- **UUIDv7 keys.** `SPOBaseObject` assigns a `Guid` version 7 key when the object is created. The key is available to link new objects before commit. Its time-ordered component improves insertion locality in providers and storage formats that preserve that order. Existing schemas can use other declared key types. [Existing databases](existing-databases.md)
- **Associations.** Assign the reference in the ObjectSpace that owns both objects. The generated reference setter maintains its inverse collection. Frelis SPO loads explicitly included paths with additional keyed statements. Keep a tracked ObjectSpace alive if the operation relies on lazy loading. [Associations](associations.md)
- **Fail-closed access.** When configured security rules, tenant or company scope, or required filters apply, use a correctly scoped ObjectSpace and a query the provider can enforce. An unsupported translation or required policy causes a typed refusal instead of evaluating the filter in memory or running an unscoped query. Keep authorization-bearing reads in the LINQ query path. [Querying](querying.md), [Security](security.md)

## Apply an authored migration

These are deployment steps for independently configured databases with registered migrations. In EF Core, apply reviewed migrations to a database initialized through migrations. In Frelis SPO, configure `SpoSchemaMode.Migrate`, register the versioned migration classes, and apply them through the factory. For a database that EF Core already manages, start by mapping and checking the installed schema. If Frelis SPO takes over schema management, use the adoption flow to record the existing structure as a baseline while preserving the database. [EF Core applying migrations](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying), [Frelis SPO migrations and adoption](migrations.md)

**EF Core**

```csharp
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;

public static class EfDeployment
{
    public static Task ApplyAsync(DbContext context) => context.Database.MigrateAsync();
}
```

**Frelis SPO**

```csharp
using System.Threading.Tasks;
using Frelis.SPO.Abstractions.ObjectSpace;

public static class SpoDeployment
{
    public static Task ApplyAsync(ISpoObjectSpaceFactory factory) => factory.MigrateAsync();
}
```

## Read a scalar with raw SQL

Use LINQ for ordinary reads. When a report requires SQL, keep the query text under application control and bind the input value through interpolation. The SQLite examples use the table names from the customer examples above. `SqlQuery<T>()` returns untracked results. Frelis SPO raw SQL bypasses normal query filters and can see soft-deleted rows. The example assumes an ordinary ObjectSpace without additional scope or filter rules. Configured policies can refuse raw SQL. [EF Core SQL queries](https://learn.microsoft.com/en-us/ef/core/querying/sql-queries), [Frelis SPO raw SQL](raw-sql.md)

**EF Core**

```csharp
using System.Collections.Generic;
using System.Linq;
using Microsoft.EntityFrameworkCore;

public static class EfReports
{
    public static List<string> FindNames(DbContext context, string name) =>
        context.Database.SqlQuery<string>($"SELECT Name AS Value FROM Customers WHERE Name = {name}").ToList();
}
```

**Frelis SPO**

```csharp
using System.Collections.Generic;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;

public static class SpoReports
{
    public static List<string> FindNames(ISpoObjectSpace space, string name)
    {
        var table = SpoSql.Identifier("customers");
        var column = SpoSql.Identifier("name");
        return space.SqlQuery<string>($"SELECT {column} FROM {table} WHERE {column} = {name}").ToList();
    }
}
```
