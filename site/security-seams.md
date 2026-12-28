# Security seams

<!-- spo-feature: security_seams -->
Available since `0.1.0-alpha.3`. Current pre-release: `0.1.0-alpha.10`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

Frelis SPO enforces row filtering, write authorization and field-level access inside the ObjectSpace and SQL pipeline through three pluggable interfaces. Applications or security modules register them on `SpoDataLayerOptions`. For the built-in roles, row-level rules, protected fields and named operations package built on these seams, see [Security](security.md) (built-in sign-in is described in [Built-in sign-in](sign-in.md)).

```csharp
var factory = SpoDataLayers.Create(d => d.Default(definition, o => o
    .UseSqlite(connectionString)
    .UseQueryFilter(new RegionQueryFilter())
    .UseWriteGate(new OrderWriteGate())
    .UseFieldAccess(new PayrollFieldAccess())
    .UseSecurityChangeSink(new PolicyCacheInvalidator())));
```

Multiple filters, gates, field-access policies and sinks may be registered; all of them apply (filters are combined with `AND`; a write or field grant requires every policy to allow it). A system ObjectSpace (`CreateSystemObjectSpace`) bypasses all three seams (never tenant isolation).

## 1. Query filter (`ISpoQueryFilter`)

```csharp
public interface ISpoQueryFilter
{
    SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context);
}
```

- Called for `SpoOperation.Read`, `Update` and `Delete`. Returning `null` adds no extra predicate; returning a `SpoFilter` adds it to the single filter pipeline (`RowScope`), which applies to every read and write path: LINQ queries, `FindObject`, `GetObjectByKey`, `Include`, `Load`, lazy and batched loads, aggregates, `GroupBy`, `ReloadObject`/`Refresh`, `GetForUpdate`, and `UPDATE`/`DELETE` `WHERE` clauses.
- **Fail closed:** a filter that cannot be translated to SQL fails the query (`SPO1013`), never falling back to client-side filtering. An empty set of allowed values renders `FALSE`.
- **Hidden related rows:** when an object references a row hidden by the read filter, loading that reference returns `null` (and a collection omits hidden children) without revealing that a hidden row exists.

## 2. Write gate (`ISpoWriteGate`)

```csharp
public interface ISpoWriteGate
{
    SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context);

    SpoGateResult CheckAdministration(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context);
}
```

- **Place in the commit pipeline:** transaction opens → row locks → sequential numbers → `OnSavingServer` → **write gate** → SQL statements.
- `Check` runs for every inserted, updated, deleted, restored and purged object (in save order) and receives `SpoChangeEntry` with `Operation`, `Type`, `Object`, `Original<T>(property)`, `Current<T>(property)` and `IsChanged(property)`. Since `0.1.0-alpha.7`, the entry also has `CompanyId` and `OriginalCompanyId`: both are null outside company mode and for a class without a company.
- Returning `SpoGateResult.Deny(reasonCode)` aborts the commit, rolls back the transaction, and throws `SpoAccessDeniedException` (`SPO1168`), naming the entity, operation and reason code (never field values).
- **Reference visibility rule:** every non-null reference set on an inserted or updated object must point to a row the context is allowed to read (checked inside the transaction before the statements run, throwing `SPO1168` if not). **Accepted race:** under snapshot/MVCC isolation without locking the referenced row, a concurrent transaction could modify the referenced row's filterable field after the visibility check; applications that need strict serialization lock the target row with `GetForUpdate`.
- **Administrative number calls:** in a model with tenant mode, company mode or a write gate, `SetNextNumber`, `CheckNumbers` and `AcceptSuppliedNumbers` from a non-system ObjectSpace call `CheckAdministration(type, SpoOperation.AdministerNumbers, context)`. The default interface implementation denies (`SPO1176`).
- **Set-based bulk gate (`ISpoBulkWriteGate`):** `ExecuteUpdate` and `ExecuteDelete` require every registered write gate to implement `ISpoBulkWriteGate` (`SPO1177` otherwise). `CheckBulk(SpoBulkChange, context)` returns `Allow`, `Deny(reasonCode)` (`SPO1168`), or `AllowWith(SpoFilter)` to append an extra SQL predicate. See [Bulk update and delete](bulk.md).

## 3. Field access (`ISpoFieldAccess`)

```csharp
public interface ISpoFieldAccess
{
    SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context);
}
```

- **Read denied (`SpoOperation.Read`):** the column is omitted from the `SELECT` list, so the value never leaves the database. Reading that property on a loaded object, reading `Original<T>` / `GetOriginalValue`, or filtering/sorting/grouping/aggregating/projecting over it throws `SpoFieldNotGrantedException` (`SPO1169`), naming the class and property.
- **Why it throws instead of returning a default:** returning `0`, `false` or `null` would silently look like real data (a salary of `0` or an unset flag) and could be written back on save. Throwing fails closed.
- **Write denied (`SpoOperation.Update` / `Insert`):** changing a not-granted field and committing throws `SpoAccessDeniedException` (`SPO1168`) and rolls back the transaction.
- **Fields required for materialization.** A model that denies the key, version, system fields or a getter without a recognized read guard fails with `SPO1170` before materialization. A plain `get => field` getter requires a read grant.

For a value property whose column can be withheld, use the protected backing-field overload. Apply the same name to both accessors.

```csharp
[SpoField(2)]
public decimal Salary
{
    get => GetPropertyValue(nameof(Salary), ref field);
    set => SetPropertyValue(nameof(Salary), ref field, value);
}
```

The generator recognizes this getter so the row can load without `Salary`. Accessing a withheld value raises `SPO1169`. You can pass an explicit backing field in both accessors instead.

### Views

Database [views](views.md) go through the same query-filter and field-access seams. A view over an entity with a global filter or a registered `ISpoQueryFilter` fails closed at activation (`SPO1339`) unless the view declares `[SpoViewFilter]`, has its own `ISpoQueryFilter`, or opts out with `[SpoViewUnrestricted("reason")]` (which is logged and never lifts tenant or company isolation). The filter of the security package is known per user, so such a model activates, and each user needs a grant for the view ([security](security.md#views)). With the security package the source classes are checked also when the grant has criteria, so for a user without an administrative role criteria never open a view. With your own `ISpoQueryFilter`, a rule for the view declares what it shows. Each view property inherits the `ISpoFieldAccess` requirements of every source field used in its projection, aggregate, `WHERE`, or `HAVING` clause.

## Security-change notice (`ISpoSecurityChangeSink`)

Mark permission/role/membership tables with `[SpoSecurityRelevant]` and register an `ISpoSecurityChangeSink` via `UseSecurityChangeSink`. After a commit that changes any marked class succeeds, Frelis SPO notifies every sink with `(tenantId, changedTypes)` so the application can bump `SecurityVersion` or invalidate its policy cache. The sinks also receive the affected types when a plain commit or a transaction block ends with an uncertain commit result (`SPO1014`).

Source: `QueryFilterSeamTests`, `WriteGateTests`, `FieldAccessTests`, `IsolationMatrixTests`, `SystemObjectSpaceTests` (run on SQLite, PostgreSQL and SQL Server).

## Compiled permissions, refresh and the commit re-check (`Frelis.SPO.Security`, experimental)

With `UseSecurity`, the rules of a user's roles are compiled into one immutable permission set per tenant, user, company and security version, and cached (4 096 sets by default, `PermissionCacheSize`; the clock evicts sets nobody asks for). The key holds the tenant's version, the built-in user's stamp or, for an external identity, the sorted role names of the company, so a changed role set or version is a new entry, never the old one. Unknown role names are part of the key and grant nothing. An identity may carry roles per company (`SpoExternalIdentity.CompanyRoles`): a company's roles are then exactly its entry.

- **First database call:** creating an ObjectSpace does no database work. At its first call it reads the tenant's version (and a built-in user's stamp and active flag) when what the instance knows is older than `SecurityRefreshInterval` (2 seconds by default), then takes its sets from the cache or compiles them. A deactivated user or a changed stamp is `SpoSecurityContextExpiredException` (`SPO1311`) and the ObjectSpace stays unopened. An external identity has no stamp: ending its access is the application's sign-in's job.
- **Commit:** inside the transaction, before the write gates, the version row is read under a shared lock (PostgreSQL, SQL Server; SQLite serializes writers) and the user checked again; a newer version recompiles first, so a write never uses a rule older than its own transaction sees, and a commit racing with a rule change is serialized before or after it. On a named data layer the re-check reads the default layer on another connection without a lock: a rule change in the last moments of the commit can be missed.
- **Changes in this instance** evict the tenant's sets at once; other instances lag at most the interval for reads.
- **Seeding:** an asynchronous first call seeds the roles defined in code once per tenant per process. A synchronous first call uses the tenant's existing roles; call `SeedRolesAsync` at onboarding.

## Query filter and field access of the package (`UseSecurity`, experimental)

`UseSecurity` registers a query filter and a field access that read the compiled sets of the ObjectSpace they filter for (internally, through a seam that hands the ObjectSpace to them; no public interface changes). Always SQL, through the one row pipeline:

- **Company-owned class:** each active company's set gives criteria for the class. Companies with equal criteria form one group, and the filter is `(company IN (@g1) AND criteria1) OR (company IN (@g2) AND criteria2) …`. A company without a grant is left out; nothing granted is constant false. One group over all active companies is just its criteria, because the company scope already restricts the rows. In external mode, with the same roles in every allowed company, the active companies are always one group.
- **Class that is not company-owned:** the current company's set applies (the one set without company mode).
- **No read grant at all** on a class (no rule of any role names it): a direct read (query, find, read by key, paging, streaming) is `SpoAccessDeniedException` with the reason `spo.type-not-granted` before any statement. A reference or include to such a class loads no object. Rows a granted rule's criteria leave out are invisible without an error. A lazy load goes through the filter and gets null, not an exception.
- **Field access:** a protected field (declared, or confidential) needs a member grant. With several active companies it is granted only when every active company that grants Read on the class also grants the field (fail closed). The key, the version and system fields are always granted, and so are the audit "by" columns (`CreatedBy`, `ModifiedBy`, `DeletedBy` and their ids): no rule can protect them, because a save needs them. `SpoUser.SecurityStamp` is always withheld from non-system reads, even with an administrative role, and is omitted from audit values and subject exports. Source: `SecurityQueryFilterTests.SpoUserSecurityStampIsWithheldFromNonSystemReads`.
- **Security data:** the package's own checks (who may change security data, the commit re-check, the version raise) read the security tables elevated, so a filter never hides them from the check; an ordinary read of those tables by a context without `security.manage` sees nothing or is refused.
- **Limits:** the answers are kept for the life of the ObjectSpace, so a rule changed meanwhile applies to the next ObjectSpace for reads. A commit with work, a set statement and a raw write re-check the stored version first; when it is newer, the ObjectSpace forgets its answers (query filters, field grants, read grants, the write gate's evaluators), so that write and every statement after it use the rule as it is now. A derived class also gets the filter of its base class. A security service made without an ObjectSpace factory has no runtime and denies everything.

Source: `SecurityQueryFilterTests`, `SecurityIsolationMatrixTests`, the golden file `security-filter.sql` of each provider.

Source: `PermissionCacheTests`, `CommitRecheckTests`, `SecurityContextTests`.
