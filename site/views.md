# Views

<!-- spo-feature: views -->
Available since `0.1.0-alpha.5`. Current pre-release: `0.1.0-alpha.10`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

A view gives a complex read a name in the database. You declare a class deriving from `SPOBaseView` or `SPOBaseView<TKey>` with a static LINQ `Define` method over your entities (or over other views). Frelis SPO translates `Define` through the same runtime query translator used for entity queries, creates a `CREATE VIEW` statement per provider, and lets you query the view with LINQ and every list helper without tracking or writing rows.

## Declaring a view

A view is a `partial` class marked with `[SpoView("...")]` (sharing the stable GUID identity space with entities) that derives directly from `SPOBaseView` (`Guid` key) or `SPOBaseView<TKey>` (`Guid`, `string`, `int`, or `long` key) and implements `ISpoView<TSelf>`:

```csharp
[SpoView("0199e3b0-19a5-7c00-8000-000000000010")]
[DefaultProperty(nameof(CustomerName))]
public partial class OpenInvoiceView : SPOBaseView<int>, ISpoView<OpenInvoiceView>
{
    public partial string CustomerName { get; init; }
    public partial int Total { get; init; }

    public static IQueryable<OpenInvoiceView> Define(ISpoViewSource s) =>
        s.Query<Invoice>()
         .Where(i => i.Total >= 100)
         .Select(i => new OpenInvoiceView
         {
             Id = i.Id,
             CustomerName = i.Customer!.Name,
             Total = i.Total,
         });
}
```

Register views on your module via `ISpoModule.Views`:

```csharp
public sealed class BillingModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Customer.SpoMetadata, Invoice.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [OpenInvoiceView.SpoMetadata];
}
```

- **Naming:** by default the database view name is `v_<ClassName>` (or `<ViewPrefix><ClassName>`), subject to the model's table prefix and naming convention. Set `Name = "..."` on `[SpoView]` to override the unprefixed name.
- **Properties:** every projected property is `partial` with `get; init;` and a supported scalar type (`SPO0101`). The source generator validates the declaration (`SPO0098`–`SPO0107`) and emits `SpoMetadata` plus a typed row reader.
- **One translator:** the generator checks only the shape of `Define`; SQL translation, type checks, and security checks run at model activation through the runtime query translator. Unsupported operators (`OrderBy`, `Skip`, `Take`, `First`, `Count`, `Distinct`, explicit `Join`, `Average` on `decimal`, protected fields, or nullable `Id`) fail closed at activation with `SPO1337`. Views may read other views, but cycles fail closed with `SPO1338`.

### Constants and why there are no parameters

A SQL `CREATE VIEW` definition cannot take bound query parameters. Inside `Define`, every constant must be a compile-time literal, `const` field, or enum member (`SPO0106`, `SPO0107`). At activation, Frelis SPO renders each typed constant through the provider's dialect literal formatter (invariant numbers/booleans, escaped strings with NUL rejected on PostgreSQL, typed dates/GUIDs) — never from runtime input and never by concatenating raw strings.

### The `Id` rule and grouped views

Every view row must have a non-null, unique `Id` (`SPO0104`, `SPO1337`). For a view over a single entity, project `Id = e.Id`. For a grouped view, project the group key — or a combined key built with `SpoViewKey.Of(...)` for multi-column group keys:

```csharp
[SpoView("0199e3b0-19a5-7c00-8000-000000000020")]
public partial class CustomerTotalsView : SPOBaseView<string>, ISpoView<CustomerTotalsView>
{
    public partial int CustomerId { get; init; }
    public partial string Region { get; init; }
    public partial int InvoiceCount { get; init; }
    public partial int SumTotal { get; init; }

    public static IQueryable<CustomerTotalsView> Define(ISpoViewSource s) =>
        s.Query<Invoice>()
         .GroupBy(i => new { i.CustomerId, i.Region })
         .Select(g => new CustomerTotalsView
         {
             Id = SpoViewKey.Of(g.Key.CustomerId, g.Key.Region),
             CustomerId = g.Key.CustomerId,
             Region = g.Key.Region,
             InvoiceCount = g.Count(),
             SumTotal = g.Sum(x => x.Total),
         });
}
```

In tests, call `await space.AssertUniqueIdsAsync<CustomerTotalsView>()` (`SpoViewAssertions`) to verify that the view produces unique keys against real sample data.

Use `SpoViewKey.Parse` to read the original parts of a combined view ID. Supply the part types in the order used in the view definition.

```csharp
var parts = SpoViewKey.Parse(row.Id, [typeof(int), typeof(string)]);
var customerId = (int)parts[0]!;
var region = (string)parts[1]!;
```

The result preserves separator characters, backslashes, empty strings and nullable parts. Invalid text, part counts or types raise `SpoKeyTextException` (SPO1505).

## Map a view owned by the application

<!-- spo-feature: existing_views -->
Since `0.1.0-alpha.5`

An existing view is an experimental, read-only mapping on SQLite, PostgreSQL and SQL Server. Use
`Existing = true` and specify the physical ID column with `IdColumn`. The ID is one column. The application
promises that every row has a unique, non-null value in that column. The model checks the catalog and does not
write the view's definition. An existing-view class has no `Define` member.

```csharp
[SpoView("64ecfcdb-cab6-4b81-9ce6-f002cdeede90", Existing = true, Name = "v_open_items", IdColumn = "item_key")]
public partial class OpenItem : SPOBaseView<int>
{
    [SpoColumn("raw_amount")]
    public partial int Amount { get; init; }
}
```

`Name` identifies the physical database view. PostgreSQL and SQL Server accept `Schema = "reports"` for a named
schema. SQLite uses its default schema. With each schema mode, the catalog check compares all expected column names
and the types the provider reports. A missing or mismatched view raises `SPO1004`. Its definition belongs to the
application's DDL. It is omitted from migration scaffolding and generated migration scripts.

**The application is responsible for isolation inside hand-written views.** A view in tenant mode must expose the
model's hidden tenant column, `TenantId` under the default convention. A view in company mode must expose
`CompanyId` under that convention. Frelis SPO filters those columns on every read. A missing or incompatible scope
column prevents activation. `[SpoViewUnrestricted]` leaves these requirements in force.

Tests: `ExistingViewTests` and `ViewDiagnosticTests`.

## Querying views

Views support every read and list helper that entities support (see [Querying](querying.md)):

- `space.Query<TView>()` (`Where`, `OrderBy`/`ThenBy`, `Skip`/`Take`, `Select`, `GroupBy`, `Count`, `Any`, aggregates)
- `space.FindObject<TView>(...)`, `space.GetObjectByKey<TView>(id)` and `GetObjectByKeyAsync<TView>(id)`
- Offset and cursor paging (`ToPage`, `ToPageAfter`)
- Dynamic filters and sorts (`Where(SpoFilter)`, `OrderBy(string)` / `ThenBy(string)`)
- Lookup lists (`ToLookupList` / `ToLookupListAsync`, using `[DefaultProperty]` when declared on the view)
- Chunked streaming (`AsEnumerable` / `AsAsyncEnumerable`)
- Server-mode collections for grids (`CreateServerCollection<TView>`)

Views are **never tracked** and **never written**:

- View instances do not enter the identity map and cannot be passed to `Delete`, `ReloadObject`, or `GetForUpdate`.
- Attempting `CreateObject<TView>()`, `ExecuteUpdate`, `ExecuteDelete`, or a raw SQL write targeting a view fails closed with `SpoObjectSpaceException` (`SPO1390`, `ViewReadOnly`).
- To edit the underlying entity behind a view row, load the entity by its key on the ObjectSpace:

```csharp
var row = await space.GetObjectByKeyAsync<OpenInvoiceView>(invoiceId);
var invoice = await space.GetObjectByKeyAsync<Invoice>(row!.Id);
```

## Migrations, `CheckOnly`, and streams

Managed views participate in schema creation, migrations, and verification across SQLite, PostgreSQL, and SQL Server (see [Migrations](migrations.md) and [Existing databases](existing-databases.md)):

- **Canonical definition hash:** stream snapshots record each view with a SHA-256 `ViewDefinitionHash` computed over entity/view IDs, field numbers, operator kinds, typed invariant literals, and storage formats. Renaming a CLR class or property does not change the hash; changing a filter constant, projection, or operator does.
- **Drop and recreate in dependency order:** `SpoMigrationBuilder.CreateView(view, selectSql)` and `DropView(view)` carry no data loss (`LosesData == false`). When a view is removed, its definition hash changes, or any source table undergoes a structural change (dropped table, rename, dropped/altered column, tenant/company switch), the scaffolder drops affected views and their transitive dependents **before** table operations (dependents first) and recreates surviving/new views **after** table operations (dependencies first).
- **`CheckOnly` and script API:** under `SpoSchemaMode.CheckOnly`, Frelis SPO never runs DDL. It lists the database's views and verifies that every model view exists (`SpoSchemaMismatchKind.MissingView`) and that its columns match in name and order (`SpoSchemaMismatchKind.ViewDiffers`), failing closed with `SPO1004` otherwise; each difference names the view. Storage types are compared where the provider reports one for a view column:
  - **PostgreSQL** reports a type for every column, so an expression column of another kind (text for a number, a decimal or double for an integer) is a difference. Lengths and precisions are not compared, and an integer column may read as another integer type, because aggregates widen it (`COUNT(*)` and `SUM` of an integer are `bigint`); `numeric` is accepted only where the model has a `bigint` (`SUM` of a `bigint`).
  - **SQLite** reports the declared type of a pass-through column, which is compared, and no type for an expression column, which is accepted while its name and position are still checked.
  - **SQL Server** reports a type for every column (`sys.columns`), so the same rule applies as on PostgreSQL: the kind of the type is compared, not its length, precision or scale; an integer column may read as another integer type (`COUNT_BIG` is `bigint`); a `decimal`, a `float` or a text type is never taken for an integer.

  The schema check at the first open of a database and the opt-in check at every open cover views: the schema fingerprints of SQLite (the view's stored definition), PostgreSQL and SQL Server include them. `SpoMigrationScaffolder.Scaffold(...).Script` renders the provider-specific `CREATE VIEW` / `DROP VIEW` SQL, in dependency order and with the definition's literals, so an application under `CheckOnly` can commit the script to its own migration tool.
- **Cross-stream dependencies:** if a view in one migration stream reads an entity or view belonging to another stream, its module must declare that dependency via `ISpoModule.DependsOnStreams`; otherwise model activation fails closed with `SPO1392` (`ViewCrossStreamWithoutDependency`).

## Security and isolation

Views enforce tenant, company, row, and field rules inside SQL and never rely on client-side filtering (see [Tenant mode](tenant-mode.md), [Company mode](company-mode.md), and [Security seams](security-seams.md)):

- **Hidden tenant and company columns:** in tenant mode, every view carries a hidden tenant column (and every join in `Define` enforces tenant equality). In company mode, every view carries a hidden company column per company-owned source. Hidden columns appear in the view's DDL and `WHERE` clauses but are never exposed on the view CLR class.
- **Grouped views in company mode:** a grouped view over a company-owned entity must include `SpoFilterContext.RowCompany` in its `GroupBy` key and in its `Id` (for example `SpoViewKey.Of(g.Key.Company, g.Key.CustomerId)`), so rows from different companies never merge into one group. Omitting it fails closed at activation with `SPO1391` (`ViewGroupedCompanyMissing`).
- **Joined company-owned sources (dropped-row rule):** when a view joins a company-owned source (such as `i.Customer!.Name`), outer queries filter the joined source's hidden company column with `(col IS NULL OR col IN (...))`. If the join matched no row (`NULL`), the outer row stays; if the join matched a row in a company the caller cannot see, **the entire view row is dropped** (including from `Count` and aggregates). This differs from entity queries, where a hidden reference property loads as `null`.
- **Row rules:** a view can declare its own row filters using `[SpoViewFilter]` (a static `SpoFilter` member on the view class) and is passed to registered `ISpoQueryFilter` implementations. If any source entity has a global filter or a registered `ISpoQueryFilter` and the view declares no rule of its own, activation fails closed with `SPO1339` (`ViewSourceRestricted`).
- **Conditions over children:** a condition such as `p.Children.Any(...)`, `Count()` or `Sum(...)` in `Where` counts the children a query would count: not soft-deleted, of the same tenant and, in company mode, of the same company as the row. A shared class cannot say which company's children to count, so a view with such a condition from a shared class to company-owned children is refused at activation (`SPO1337`).
- **Hierarchies:** a filter on a class above or below a class the view reads restricts that class, so the view needs its own rule as for a filter on the class itself (`SPO1339`).
- **Field rules:** every view property inherits the `ISpoFieldAccess` requirements of all source fields it uses — whether projected, aggregated, computed in an expression (`i.Amount * 2`, a function, a computed group key), or referenced in `WHERE`/`HAVING`. A column or condition whose source fields cannot be named is refused at activation (`SPO1337`). If any required source field is not granted for `SpoOperation.Read`, the view property is omitted from `SELECT` and reading, filtering, sorting, or projecting it throws `SPO1169`.
- **Aggregates over restricted rows:** a database view computes `COUNT`, `SUM`, `MIN`, and `MAX` over the rows permitted by tenant, company, and view-level row rules — which may include individual underlying rows that a user cannot read one by one through entity-level rules. Design grouped views accordingly.
- **Security package:** a role reads a view only with a grant for it, and a view without its own declaration never shows more than the rights to its classes allow. See [views in security](security.md#views).
- **Opt-out (`[SpoViewUnrestricted("reason")]`):** marks a view as intentionally bypassing row and field rules (for example, an executive summary). Activation logs `SpoTraceEvent.ViewUnrestricted` with the view name and reason. **`[SpoViewUnrestricted]` never lifts tenant or company isolation.**

Source: `ViewGenerationTests`, `ViewDiagnosticTests`, `ViewDefinitionTests`, `ViewQueryTests`, `ViewSecurityTests`, `ViewMigrationTests`, `IsolationMatrixTests`, `LiteralRenderingTests`.
