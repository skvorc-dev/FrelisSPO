# Company mode

<!-- spo-feature: tenant_company_mode -->
Available since `0.1.0-alpha.3`. Current pre-release: `0.1.0-alpha.11`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

Company mode partitions selected entity classes by company inside a tenant (or in a single-tenant database). Unlike tenant mode, where every table is isolated, company mode distinguishes **company-owned** classes from **shared** classes.

## Declare company-owned classes

Enable company mode on the model builder and mark each owned class with `[SpoCompanyOwned]`:

```csharp
[SpoCompanyOwned]
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5d04")]
public partial class Order : SPOLiteObject<int>
{
    private Customer? customer;

    [SpoField(1), SpoAssociation("Order-Customer")]
    public Customer? Customer { get => customer; set => SetPropertyValue(nameof(Customer), ref customer, value); }
    [SpoField(2), SpoSequential] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

var definition = new SpoModelBuilder()
    .AddModule<SalesModule>()
    .UseCompanyMode()
    .Define();
```

- **Company-owned classes** get a hidden, non-nullable `CompanyId` column (`company_id` under `SnakeCase`), placed behind `TenantId` when tenant mode is also enabled.
- **Not-marked classes** are shared across companies (within the tenant, when tenant mode is on) and have no company column.
- **`[SpoCompanyOwned]` without `UseCompanyMode()`** fails model activation (`SPO1158`).
- **Ownership boundary:** a shared class must not reference a company-owned class (`SPO0069` at build time in one compilation, `SPO1156` at activation across assemblies), and a many-to-many association must not join a company-owned class with a shared class (`SPO0070` / `SPO1157`). A company-owned class **may** reference a shared class.

## Keys and database enforcement

An `Id` belongs to one company within its tenant: two companies of the same tenant cannot hold the same `Id`, so an ObjectSpace that sees several active companies keeps one row per `Id` in its identity map.

| Mode | Primary key | Unique key | Foreign key to owned table | Foreign key to shared table |
|---|---|---|---|---|
| Company only | `(`Id`)` | `(`CompanyId`, `Id`)` | `(`CompanyId`, `Ref`)` → `(`CompanyId`, `Id`)` | `(`Ref`)` → `(`Id`)` |
| Tenant + company | `(`TenantId`, `Id`)` | `(`TenantId`, `CompanyId`, `Id`)` | `(`TenantId`, `CompanyId`, `Ref`)` → `(`TenantId`, `CompanyId`, `Id`)` | `(`TenantId`, `Ref`)` → `(`TenantId`, `Id`)` |

- Link tables between company-owned classes lead their primary key with `([TenantId,] CompanyId)`.
- Unique indexes on company-owned classes lead with `([TenantId,] CompanyId)`, so each company has its own unique codes and sequential-number series.
- The database itself refuses any reference across companies.

## Current and active companies

Every `ISpoObjectSpace` in company mode requires an `ISpoExecutionContext` with `CurrentCompanyId` set (`SPO1145`) and included in `ActiveCompanyIds` (`SPO1146`):

```csharp
var context = SpoExecutionContext.Create(b =>
{
    b.CurrentCompanyId = companyA;       // automatically added to ActiveCompanyIds
    b.ActiveCompanyIds.Add(companyB);    // reads see both companies
});
using var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });
```

- **Reads, updates, deletes and locks** filter company-owned tables to `ActiveCompanyIds` (`company_id = ANY(@companies)` on PostgreSQL, `IN (...)` on SQLite and SQL Server; an empty active set renders `FALSE`). This applies to keyed paths (`GetObjectByKey`, `GetForUpdate`, `ReloadObject`) as well: a row of an inactive company is not found. A derived class's operation filter also applies when a keyed update or delete writes the root table, or a keyed lock is requested through the root type.
- **New top-level rows** are stamped with `CurrentCompanyId`. Before the first save, `space.SetCompanyOf(obj, companyB)` can place a new top-level row into another of the context's active companies (`SPO1160` if the company is not active, `SPO1161` if the class is not company-owned).
- **Owned rows** (aggregated children and many-to-many link rows between company-owned classes) automatically take their **owner's** company, even when `CurrentCompanyId` differs. Calling `SetCompanyOf` on an owned row is refused (`SPO1163`).
- **A saved row keeps its company:** calling `SetCompanyOf` on a saved row is refused (`SPO1162`) and nothing is written. To move data to another company, copy it into the target company with new `Id`s and delete the old rows.
- Use `await space.GetCompanyOfAsync(obj, cancellationToken)` in asynchronous code. It reads the row or owner asynchronously if the company is not already known.
- `space.GetCompanyOf(obj)` returns the company `Guid` of a tracked company-owned object (`SPO1161` for a shared class). In a child ObjectSpace this and `SetCompanyOf` also work on an object the parent has not saved yet; the child's commit takes the choice to the parent. Until that commit the choice is a pending change of the child (`IsModified`, `ModifiedObjects`), dropped by `Rollback`, `Discard` and `ReloadObject`. If the parent saves the object first, the child reports the saved row's company and its commit is refused (`SPO1162`). A non-persistent ObjectSpace in that situation reports the saved row's company too; its commit succeeds, writes nothing and drops the choice.
- **Sequential numbers:** counters for company-owned classes are stored per company in `spo_sequence` (shared classes use `Guid.Empty`).

## Company-owned audit entries

> **Known issue in `0.1.0-alpha.6`.** In company mode with change auditing enabled, saving a company-owned many-to-many link could fail, deleting an endpoint could omit a link-removal entry, and an audit row for a hard-deleted owned object or a system privacy operation could have no company. A company-owned class on the boxed row path could also use the current company's ID in its audit entry. Readers with audit permission in another company could see entries treated as shared. Fixed in `0.1.0-alpha.7`. Saves record the row or link's company, and old row-specific entries of an owned class with no company are visible only to a system reader. Read audit entries also record each loaded row's company (grouping multi-company reads per company, and writing one entry per active company for rowless reads). See [company-owned changes in the audit trail](audit.md#company-owned-changes) for details and the read-only review query.

## Switching company ownership through migrations

`SpoMigrationScaffolder` scaffolds `MarkCompanyOwned`, `UnmarkCompanyOwned`, `EnableCompanyMode` and `DisableCompanyMode` on SQLite, PostgreSQL and SQL Server:

- **Marking a class with rows (`MarkCompanyOwned`):** the scaffold writes `#error` until you supply `existingRowsCompany` (`Guid.Empty` is refused). Existing rows get that company, keys/foreign keys/indexes are rebuilt in the company shape, and counter rows for the class move to that company.
- **Unmarking (`UnmarkCompanyOwned`):** requires `AllowDataLoss = true`. Each counter series is merged at its highest `next_value` so no number is issued twice. If two companies used the same unique code or number, the database refuses the unique index and the switch fails as `SPO1152` with everything rolled back.
- **Counter table (`EnableCompanyMode` / `DisableCompanyMode`) and SQL Server key lengths:** adds or removes the company column on `spo_sequence` and adjusts `series_key` length (`440↔432` without tenant mode, `432↔424` with tenant mode; `SPO1150` if a stored key is too long). On SQL Server, undeclared key/indexed `nvarchar` columns also shorten `450→442` (`442→434` with tenant mode) when turning company mode on and grow back when turning it off, preserving declared `[SpoMaxLength]` columns and refusing stored texts that exceed the new limit (`SPO1150`). `DisableCompanyMode` requires `AllowDataLoss = true` and is refused (`SPO1152`) while any counter still belongs to a company.
- **Baseline:** the application's baseline adopts a database created from the model before any migration existed (no `spo_migrations` table). Export the snapshot with `ExportSchemaSnapshot()`, which now carries tenant and company mode; adoption checks the database in the company shape, as `CheckOnly` does, and refuses a mismatch (`SPO1059`) before it stamps anything. An existing counter table (`[SpoSequential]` numbers) is checked and adopted with it.
- **Module streams:** a module scaffolds its migrations with `UseCompanyMode()`; see [Module streams in company mode](migrations.md#module-streams-in-company-mode).
- **Still refused:** a module stream baseline in company mode (`SPO1159`) or tenant-only mode (`SPO1148`), a company ownership switch in a module's migration (`SPO1159`), and an application migration turning tenant mode on beside company-mode module migrations (`SPO1148`).

Source: `CompanySchemaTests`, `CompanyModeTests`, `CompanyCounterTests`, `CompanyMigrationTests`, `CompanySwitchTests`, `CompanyOwnedDiagnosticTests` (run on SQLite, PostgreSQL and SQL Server).
