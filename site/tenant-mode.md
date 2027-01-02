# Tenant mode

<!-- spo-feature: tenant_company_mode -->
Available since `0.1.0-alpha.3`. Current pre-release: `0.1.0-alpha.11`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

Tenant mode isolates every row in the database by a hidden `Guid` column (`TenantId`, or `tenant_id` under `SnakeCase`). Nothing is shared between tenants: every table, link table and sequential-number counter belongs to one tenant, and the database itself enforces the boundary through composite keys and composite foreign keys.

## Turn tenant mode on

Call `UseTenantMode()` on `SpoModelBuilder`:

```csharp
var definition = new SpoModelBuilder()
    .AddModule<BillingModule>()
    .UseTenantMode()
    .Define();
```

Every `ISpoObjectSpace` opened on a tenant-mode model requires an `ISpoExecutionContext` with a non-empty `TenantId` (`SPO1144` if missing). `Guid.Empty` is refused when building the context.

```csharp
var context = SpoExecutionContext.Create(b =>
{
    b.TenantId = tenantId;
    b.UserId = "alice";
});
using var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });
```

## What the database enforces

In tenant mode, Frelis SPO adds the hidden, non-nullable tenant column to every table and rewrites keys, foreign keys and indexes:

| Mode | Primary key | Foreign key | Unique indexes |
|---|---|---|---|
| Off | `(`Id`)` | `(`Ref`)` → `(`Id`)` | As declared |
| Tenant mode | `(`TenantId`, `Id`)` | `(`TenantId`, `Ref`)` → `(`TenantId`, `Id`)` | Lead with `TenantId` |

- **Two tenants may hold the same `Id`** in the same table because the primary key leads with `TenantId`.
- **Cross-tenant references are impossible at the database level:** every foreign key includes `TenantId` on both sides, so even raw SQL cannot point a row of tenant A at a row of tenant B.
- **No shared tables:** reference data (countries, currencies, lookup tables) lives per tenant; the application seeds it for each tenant.
- **Every read and write path is filtered:** queries, `FindObject`, `GetObjectByKey`, `Include`, `Load`, lazy and batched loads, `Count`/`Any`/aggregates, `GroupBy`, `ReloadObject`/`Refresh`, `GetForUpdate`, `UPDATE`/`DELETE` `WHERE` clauses, link tables, delete guards, and sequential-number counters all pass through one filter pipeline (`tenant_id = @tenant` as a typed `Guid` parameter).
- **Hidden column:** the tenant column is never a C# property and never appears in results, traces, events or the messages Frelis SPO writes. The database's own error stays attached as `InnerException`, and its text can name the column and, on SQL Server, the values of a duplicate key, the tenant's among them: do not show inner exceptions to users. For diagnostics, `space.GetTenantOf(obj)` returns the tenant of a tracked object (`SPO1155` when the model is not in tenant mode).
- **Limits:** because the 16-byte tenant column leads every key, SQL Server shortens undeclared key/indexed string columns from `nvarchar(450)` to `nvarchar(442)` (or `434` with company mode too), and the sequential-number `series_key` limit is `432` characters on all providers (`424` with company mode too; `SPO1123`).

## Switching tenant mode on an existing database

Use `SpoMigrationScaffolder` to scaffold `EnableTenantMode` or `DisableTenantMode`:

- **Enabling (`EnableTenantMode`):** the scaffolded C# class emits `#error` until you supply the `existingRowsTenant` `Guid` for rows already in the database (`Guid.Empty` is refused). Before changing any table, Frelis SPO checks that no `spo_sequence.series_key` exceeds the tenant-mode limit (`SPO1150`). On SQLite tables are rebuilt; on PostgreSQL and SQL Server tables are altered in place with `ALTER TABLE`.
- **Disabling (`DisableTenantMode`):** drops the tenant column, so the migration requires `AllowDataLoss = true`. Before changing any table, Frelis SPO checks that every table holds at most one distinct tenant (`SPO1151`).
- **Module streams:** plain module migrations are lifted into the tenant shape at plan time with their original checksum; an application `EnableTenantMode` converts module tables too. See [Migrations](migrations.md#modules-and-tenant-mode).

## System ObjectSpace

A system ObjectSpace (`factory.CreateSystemObjectSpace(reason, scope)`) bypasses security seams (query filters, write gates, field access) and named global filters, **never** tenant isolation:

- **One tenant (`SpoTenantScope.ForTenant(tenantId)`):** reads and writes rows of that single tenant. Every write is stamped with `tenantId`.
- **All tenants (`SpoTenantScope.AllTenants`):** strictly read-only, for projections and aggregates across tenants (for example background billing or reporting). Project `SpoFilterContext.RowTenant` to read each row's tenant `Guid`. Entity queries, `GetObjectByKey`, lazy loads, `CreateObject`, `CommitChanges` and any write are refused with `SPO1172`.
- Passing a scope that does not fit the model (for example `ForTenant` on a model without tenant mode) fails immediately with `SPO1171`.
- Creating a system ObjectSpace requires `SpoDataLayerOptions.AllowSystemObjectSpace = true` and a non-empty `reason`. The option is **false by default** (a host opts in per data layer); without it creation fails with `SPO1131`. In configuration it is the key `AllowSystemObjectSpace`.
- To see every creation, register a sink with `SpoDataLayerOptions.UseSystemObjectSpaceSink(ISpoSystemObjectSpaceSink)`. It is called once per successful creation with the data layer name, the kind of scope (`Unscoped`, `Tenant`, `Companies` or `AllTenants`) and the cleaned reason, never a tenant id, company id or row value. It is not called for a refusal. A sink that throws fails the creation with its exception and the new ObjectSpace is disposed.

Source: `TenantSchemaTests`, `TenantIsolationTests`, `TenantMigrationTests`, `SystemObjectSpaceTests` (run on SQLite, PostgreSQL and SQL Server).
