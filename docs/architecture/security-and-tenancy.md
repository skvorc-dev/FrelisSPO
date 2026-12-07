# Security and tenancy

**Status: specified** for the 10.0 target. Nothing on this page is available today except the fail-closed activation
check for declared policies, the experimental execution context, the experimental query-filter seam (card P1.F10.7) and the
experimental write gate (card P1.F10.8) and experimental field access (card P1.F10.9). Tenant and company mode and global filters
are planned (step F10); users, roles and sign-in are planned (step F14).

How Frelis SPO isolates tenants and companies, where a security policy plugs in, and what the optional users-and-roles
package adds. Sources: D-33, D-88, D-89, D-105 (8) and (9), D-111, D-127, D-128, D-129, D-142, D-144, step files
P1-F10 and P1-F14.

## Layers

```mermaid
flowchart TB
    ctx["Execution context: tenant, companies, user, roles"]
    subgraph pipe["One filter pipeline (F10)"]
        t["Tenant filter"] --> c["Company filter"] --> sd["Soft delete"] --> gf["Named global filters"] --> qf["Query-filter seam"]
    end
    ctx --> t
    qf --> reads["Every read: queries, loads, includes, counts, views, bulk"]
    ctx --> gate["Write gate, in the commit"]
    ctx --> fa["Field access"]
    policy["A policy: the application's own, or users and roles (F14)"] --> qf
    policy --> gate
    policy --> fa
```

Tenant and company isolation are part of the schema and of every statement. The three seams are where a policy
decides. Users and roles are one policy, shipped as an optional package; an application with its own identity system
implements the seams itself.

## Fail closed — Available (D-33)

A model that declares a tenant, row or field restriction the provider cannot enforce fails at activation. From step
F10 on: a rule that cannot become SQL fails the query, and an empty set of allowed values renders `FALSE`.

## Execution context

The ObjectSpace carries who is asking and for whom. The experimental shape is Available
([execution context](execution-context.md)); the final shape is Planned (card P1.F10.1): immutable and validated, with
`TenantId` and company ids as `Guid`s, the current company for stamping, the set of active companies for reading, the
user id as text, roles, an `IsSystem` flag that only the factory's system ObjectSpace sets, and an item bag.

## Tenant mode — Available, experimental (step F10, D-88)

`UseTenantMode()` makes every row belong to one tenant.

- A hidden tenant column on every table of application rows: entity tables, many-to-many link tables and the counter
  table of sequential numbers; the migration history stays global. It is named `TenantId` after the naming convention
  (`tenant_id` with snake case), is a non-null Guid, comes first, and has the reserved field number 1000010; a property
  that maps to the same name fails activation (`SPO1149`). It is not a C# property and never appears in results,
  messages, traces or events.
- Keys are per tenant: the primary key is (`TenantId`, `Id`), every foreign key is (`TenantId`, ref) → (`TenantId`,
  `Id`) with `MATCH SIMPLE` (a null reference stays valid), and every index leads with it. Two tenants may hold the
  same `Id`, and the database itself refuses a reference across tenants. `CheckOnly` names a missing tenant column
  (`MissingColumn`), a key without it (`KeyDiffers`) and, in tenant mode only, a foreign key without that shape
  (`ForeignKeyMissing`).
- Two limits shrink by the 16 bytes the tenant column adds to every key, so a key stays inside SQL Server's 900 bytes:
  on SQL Server a string key, reference or link column without a declared length is `nvarchar(442)` (450 without
  tenant mode; a declared length that does not fit is refused at activation, `SPO1104`), and the series key of a
  sequential number is at most 432 characters on every provider (440 without tenant mode; `SPO1123`).
- Built so far: the schema (card P1.F10.3a), on SQLite, PostgreSQL and SQL Server, and stamping and the tenant filter
  in every path (card P1.F10.4). `UseTenantMode()` is public and experimental (D-64) since card P1.F10.4b.
- Switching (card P1.F10.3b-1): `EnableTenantMode(existingRows, column, tables)` gives every existing row the named
  tenant and rebuilds keys, foreign keys and indexes with the tenant column in front; `DisableTenantMode` goes back
  and is refused while a table holds more than one tenant (`SPO1151`). SQLite rebuilds the tables (card P1.F10.3b-1);
  PostgreSQL and SQL Server change them with `ALTER TABLE`, so a switched table has the tenant column last while a
  created one has it first, which `CheckOnly` does not compare (card P1.F10.3b-2).
- Module streams (card P1.F10.15): a module writes its migrations without tenant mode, and Frelis SPO gives them the
  tenant shape when the model is in tenant mode, as the schema builder and the application's scaffold write it: the
  tenant column first, keys, foreign keys and unique keys led by it, every index led by it under the convention's tenant
  name (a drop follows that name). The checksum stays the module's own, so a module migration has one checksum in both
  modes. When the application's history turns tenant mode on, a database below that migration runs pending module
  migrations as written and the switch converts the module tables with its own (module streams run first, so they are
  plain then); a database past it runs their tenant shape, and a replay from empty runs them as written, then the
  switch, so replay equals create. Refused with `SPO1148`: a module stream's raw SQL or tenant or company switch (they
  cannot be lifted), a module stream's baseline (its snapshot is plain), module migrations with company mode on too.
  Not covered: a history that turns tenant mode off and on again while module streams have migrations.
- New rows are stamped from the context; every read and write path carries the tenant predicate as a parameter.
  Card P1.F10.4a builds this as one internal pipeline, the row scope: the ObjectSpace works with a view of each entity
  table without the tenant column, and the row scope turns every statement for it into a statement for the stored
  table. The tenant becomes the first condition of each filter (`"TenantId" = @p0 AND (…)`, so an `OR` in the user's
  filter cannot widen it), including a joined table and the delete guard's existence checks. It also becomes a part of
  every key (get-by-key, reload, `GetForUpdate`, the `WHERE` of an update or delete) and the stamped value of an insert;
  it is never updated. A row of another tenant is not found: an update or delete of it changes no row and fails as
  row missing (`SPO1021`) or a concurrency conflict.
- Fail closed: the shared SQL renderer refuses, on every provider, a query, count, aggregate or existence check on a
  tenant table without the row scope, and a keyed statement or insert without the tenant column (`SPO1153`). The tenant
  is always a typed `Guid` parameter, never text.
- The raw provider API (`ISpoConnection`) is a trust boundary like raw SQL: a caller of its keyed members (`ReadRow`,
  `Update`, `Delete`, `Insert`) passes the whole stored key and row, tenant included, and is responsible for it. Its
  `Query`, `Count`, `Any` and `Aggregate` on a tenant table are refused (`SPO1153`), because only an ObjectSpace adds the
  scope.
- Link tables and counters (card P1.F10.4b): a many-to-many link row is stamped with the tenant, deleted by its key
  with the tenant, and read behind the scope, also when the link rows of a deleted object go with it. The counter of a
  sequential number is keyed by the tenant, and the highest stored number it starts behind is read only from the
  tenant's rows, so every tenant has its own series starting at 1; starting a series (`SetNextNumber`), supplied
  numbers and `CheckNumbers` see only the tenant's counter and rows. In each statement the tenant is a parameter of its
  own, on all three providers.
- Administrative number calls (card P1.F10.11): with tenant mode, company mode or a write gate, `SetNextNumber`,
  `CheckNumbers` and a commit with supplied numbers inside `AcceptSuppliedNumbers` run only in a system ObjectSpace or
  when every write gate allows them through `ISpoWriteGate.CheckAdministration` with `SpoOperation.AdministerNumbers`
  (proposed); the default answer of that member is a denial, and without any gate the call is refused (`SPO1176`).
  Either way the call works on the ObjectSpace's own tenant and company only.
- Typed row access (D-107) works in tenant mode: the row table is bound to the stored table, and the tenant column has
  a slot behind the entity's own, which the row scope writes on insert and no generated code reads.
- `space.GetTenantOf(obj)` names the tenant of a tracked object for diagnostics: the tenant of the ObjectSpace, since
  one ObjectSpace is one tenant. An ObjectSpace without a tenant (no tenant mode) throws
  `SPO1155`.
- `CheckSchemaOnEveryOpen` on PostgreSQL reads one catalog fingerprint in tenant mode too: it covers the foreign keys,
  which `CheckOnly` compares there.
- Nothing is shared between tenants. Reference data lives per tenant; the application seeds it.
- Switching the mode on or off is a migration.
- Off means no columns, no predicates and no cost.

**A database per tenant — Planned (card P1.F10.13, D-129).** A data layer may choose its database per ObjectSpace from
the execution context, with or without tenant mode: one activated layer per target, bounded and evicted when idle,
migrations per target.

## Company mode — In progress: schema, stamping and filter (step F10, D-88, D-156, D-157)

`UseCompanyMode()` with `[SpoCompanyOwned]` classes adds a second level inside a tenant: keys per company, references
only within a company, a new top-level row stamped with the current company and an owned row (an aggregated child, a
link row) with its owner's company. Reads see the active companies of the context.

Built so far (cards P1.F10.5a-1 and P1.F10.5a-2), on SQLite, PostgreSQL and SQL Server; `UseCompanyMode()` is public and
experimental:

- The table of a company-owned class has a hidden, non-null company column (a `Guid`) behind the tenant column, named
  `CompanyId` after the naming convention (`company_id` with snake case), with the reserved field number 1000011; a
  property that maps to the same name is a duplicate column (`SPO1016`). A shared class (not company-owned) has no such
  column; its rows are shared by every company of the tenant. It works with or without tenant mode.
- Keys (D-156): the primary key stays ([`TenantId`,] `Id`), so an `Id` is unique in its tenant whatever its company and
  the same `Id` in a second company is refused by the database. A unique key ([`TenantId`,] `CompanyId`, `Id`) is the
  target of references: a reference to a company-owned class is the foreign key ([`TenantId`,] `CompanyId`, ref) →
  that unique key, so the database refuses a reference across companies; a null reference stays valid. A reference from
  an owned class to a shared class stays ([`TenantId`,] ref) → ([`TenantId`,] `Id`).
- A link table between two company-owned classes has one company column that both foreign keys share, in its primary key
  ([`TenantId`,] `CompanyId`, a, b): a link row joins rows of one company only.
- Every unique index of a company-owned table leads with ([`TenantId`,] `CompanyId`): declared indexes, the
  sequential-number index and a one-to-one reference. The plain index of a foreign key has the foreign key's columns.
- Refused (D-157): a shared class that references a company-owned class (`SPO0069` from the generator, `SPO1156` at
  activation for classes the generator did not see together), a many-to-many between an owned and a shared class
  (`SPO0070`, `SPO1157`), and `[SpoCompanyOwned]` without company mode (`SPO1158`).
- On SQL Server a string key, reference or link column without a declared length is `nvarchar(434)` in every table of a
  model in company mode with tenant mode (`nvarchar(442)` with company mode alone), so the unique key with both hidden
  columns stays inside 900 bytes and a reference column has the length of the key it refers to.
- `CheckOnly` names a missing company column (`MissingColumn`) and, in company mode, a foreign key without the model's
  shape (`ForeignKeyMissing`).
- The filter (card P1.F10.5a-2, D-157 (1)): every statement on a company-owned table carries the active companies of the
  execution context, in the one pipeline of the tenant filter (`RowScope`), behind the tenant: `"CompanyId" = ANY(@p)`
  with one array parameter on PostgreSQL, `"CompanyId" IN (@p1, …)` on SQLite and SQL Server, and a false literal for an
  empty set, never `IN ()`. Queries, `FindObject`, counts, aggregates, `GroupBy`, paging, `Include`, lazy and batched
  loads, collections, link rows, the delete guard, `ReloadObject` and `Refresh`. Keyed statements too: a read, lock,
  update or delete by `Id` gets the active companies behind its key, so a row of a company that is not active is not
  found (null, or the usual row-missing error). The companies are typed `Guid` parameters, never text.
- Stamping: a new top-level row gets the context's `CurrentCompanyId`; an owned row gets its owner's company even when
  the current company differs: an aggregated child (through its reference to the owner, or an owner's aggregated
  reference) and a link row (its first end's; the database requires the second end's to match). The company of a saved
  owner is read once from its row. `ISpoObjectSpace.SetCompanyOf(obj, companyId)` puts a new top-level row into another
  active company before its first save; `GetCompanyOf(obj)` tells a tracked object's company.
- Refused: `SetCompanyOf` with a company that is not active (`SPO1160`), on an owned row (`SPO1163`) and, until card
  P1.F10.5b, on a saved row (`SPO1162`, temporary); either call on a shared class or without company mode (`SPO1161`).
  The raw `ISpoConnection` API refuses a query, keyed statement or insert on a company-owned table without the scope
  (`SPO1153`).
- A company-owned class is read and written through the generated typed row code (card P1.F6.3): the hidden company
  column is a slot that an insert writes with the company the ObjectSpace chose for the row, never generated code; a
  read, update or delete by key carries the active companies as parameters behind the key, as the boxed path does. The
  cached get-by-key statement is shared by every context with the same number of active companies. New rows are
  inserted in multi-row statements like any other class; batched updates and deletes (PostgreSQL, SQL Server) leave
  company-owned classes out and write them row by row. A class of a hierarchy, a composite key, a query filter or a
  withheld field still takes the boxed path.
- Counters per company (card P1.F10.5a-3, D-157 (4)): in company mode the counter table of sequential numbers has a
  hidden company column behind the tenant column, in its key, so two companies of one tenant number independently, and
  the highest stored number a series starts behind is read from the company's rows only. A new row is numbered in the
  company it is stamped with: the current company's, the owner's for an aggregated child, or the one `SetCompanyOf`
  chose. A class that is not company-owned has one series per tenant (its counter rows carry the empty company).
  `SetNextNumber` and `CheckNumbers` work on the series of the **current** company. The company is a parameter of its own
  in each statement, on all three providers. The series key of a sequential number is at most 432 characters in company
  mode, and 424 with tenant mode too, on every provider (the key of the counter table stays inside SQL Server's 900
  bytes); the text of the key is not changed.
- Migrations (card P1.F10.5b, first part): the application's migrations create and drop company-owned tables. The
  scaffolder writes the company shape explicitly: the hidden company column behind the tenant column, the primary key
  without it, the unique key ([tenant,] company, key), foreign keys between company-owned tables led by
  ([tenant,] company) and referring to that unique key, and indexes led by ([tenant,] company), except the plain index of
  a reference to a shared class. Frelis SPO's counter table is created with the company column in company mode. A model in
  company mode replays to the schema it creates (`Migrate`, `RequireCurrent`, `SpoMigrationVerifier.ReplayMatchesModel`).
- Switching ownership of a class that has rows (card P1.F10.5c-1, D-159, SQLite): `MarkCompanyOwned(existingRowsCompany,
  column, tables, links, entityIds)` gives every existing row the named company (the scaffold writes `#error` until it is
  filled in; `Guid.Empty` is refused), adds the company key, rebuilds references and indexes in the company shape, and moves
  the class's counters to that company. `UnmarkCompanyOwned` rebuilds everything without the company column, drops it
  (data loss) and merges each counter series at its highest next number; a unique index that two companies' rows would
  then break fails as `SPO1152`. `EnableCompanyMode` and `DisableCompanyMode` add or drop the counter table's company
  column. A company-owned table that refers to a switched class gets its reference rebuilt; a row of another company then
  breaks the reference and the migration rolls back.
- Not yet, and refused until then with the temporary code `SPO1159`: those switches on PostgreSQL and SQL Server (card
  P1.F10.5c-2), and in company mode a baseline of a module's stream or a company switch in a module's migration (at activation). Module migrations run in company mode, written in the company shape (card P1.F9.12). The application's baseline works in company mode (card P1.F10.21). Moving a saved row to another company is refused with
  `SPO1162`.
- Not covered on SQL Server: a company-owned table whose key is a text without a declared length is created through a
  migration as `nvarchar(450)`, not as the shorter length a created schema of company mode uses; declare the length
  (`[SpoMaxLength]`) or use a `Guid` or integer key.

## The three seams — Planned (step F10); the query filter (card P1.F10.7), the write gate (card P1.F10.8) and field access (card P1.F10.9) are experimental

| Seam | Decides | Enforced |
|---|---|---|
| Query filter | Which rows a statement may read, update or delete, as a `SpoFilter` per type and operation | In SQL, in every read path, joined rows and counts included, and in the `WHERE` of updates and deletes |
| Write gate | Whether one change is allowed, seeing old and new values | In the commit, inside the transaction, before the statements |
| Field access | Which fields are granted for read or write | A field not granted for read is never selected, throws when read and cannot be filtered, sorted, grouped, aggregated or projected; one not granted for write fails the commit |

All three are enforced on the server. A related row the user may not see acts as null in entity queries. A hidden
reference target cannot be probed through the write gate.

The query filter (experimental, card P1.F10.7) is registered per data layer with `o.UseQueryFilter(ISpoQueryFilter)`.
Several are ANDed; a null answer adds nothing, so the SQL is the SQL without a filter. An ObjectSpace asks each filter
once per entity type and operation and keeps the answer. The filter joins the one pipeline (`RowScope`) behind the
tenant and company scope, so a query reads `tenant AND companies AND (own filter AND query filters)`, and a keyed
statement `key AND companies AND (query filter)`. A hidden row is not there: a reference to it loads as null, a
collection leaves it out, `GetObjectByKey` and `GetForUpdate` return null, `ReloadObject` reports the row gone, and an
update or delete of it changes no row and is the existing concurrency or row-missing error. A filter that cannot be
rendered fails the statement (`SPO1013`), and one built for another entity is `SPO1164`; nothing is evaluated in
memory. Not filtered, because they need every row of the tenant and return no row data: inserts (the write gate's
job), the seeding `MAX` and the administrative calls of number series, and the delete guard, whose error names only
the keys of referrers the context can read and counts the rest (`SpoReferringClass.HiddenCount`). A class a filter
restricts is read and written without the generated typed row code. The rules are the ObjectSpace's; raw SQL and the
system ObjectSpace rules are in [System ObjectSpace](#system-objectspace--available-experimental-card-p1f1010); raw SQL comes with step F21.

## Write gate — Available, experimental (card P1.F10.8, D-88, D-78, D-123)

A write gate is registered per data layer with `o.UseWriteGate(ISpoWriteGate)`; several gates all have to allow. A
commit asks them inside its transaction, after the row locks, the sequential numbers and `OnSavingServer`, and before
its first statement, once per object it inserts, updates, deletes, restores or purges (`SpoWriteOperation`). The gate
gets a `SpoChangeEntry`: the object, its entity metadata, the operation, the changed properties, and `Original<T>` and
`Current<T>` read through the change tracking, without copies; the entry is valid only during the call. It answers
`SpoGateResult.Allow` or `SpoGateResult.Deny(reasonCode)`; the default value of `SpoGateResult` is a denial, so an
answer nobody set fails closed. A denial throws `SpoAccessDeniedException` (`SPO1168`) with the entity, the operation
and the reason code, never values. The whole commit fails: the transaction is rolled back (inside a transaction block,
only that commit, behind its savepoint), nothing is written and the objects keep their changes, as after any failed
commit (D-123).

Built-in rules run before the gates, with or without a gate, whenever a mode or a filter is on:

- **A reference the commit sets must point to a row the context can read** (`spo.reference-not-readable`): every
  non-null reference of an insert and every changed reference of an update or restore whose target class a registered
  query filter restricts for reads. Named global filters, like soft delete, do not restrict writes (D-128) and take no
  part. A target created in the same commit is evaluated in memory, with
  `CreatedBy` and `ModifiedBy` as the insert will stamp them; existing targets are counted with one statement per
  target class through the read pipeline, behind the commit's row locks. A target hidden by another transaction between
  the check and the statement is an accepted race; tenant and company isolation are still guaranteed by the foreign keys.
- **An update or delete must match the query filter of its operation on the old values**, and an update on its new
  values too (`spo.row-filter`), evaluated in memory, so a row cannot be moved into or out of a user's reach unless the
  rule allows both sides.
- **Company mode** (`spo.company`): a new top-level row needs an active company; a saved owned row moved under an owner
  of another company is refused before the database's composite foreign key would be.

A system ObjectSpace does not ask the gates and skips the two rules of the query filters; the company rules stay. Without
a gate, a query filter or company mode nothing runs and nothing is allocated. Not yet covered: link
rows of many-to-many associations (step F10 later cards), an explanation of which role and rule denied (step F14),
recording denied attempts (step F15).

## Field access — Available, experimental (card P1.F10.9, D-88, D-106, D-107)

A field access is registered per data layer with `o.UseFieldAccess(ISpoFieldAccess)`; with several, every one has to
grant. An ObjectSpace asks it once per entity type for every persistent field, with `SpoOperation.Read` for reads and
`SpoOperation.Update` for any write, and keeps the answers (`SpoFieldGrant.Granted` or `Denied`; the default value is a
denial, so an answer nobody set fails closed).

- **Read denied.** The column is rendered as `NULL` in its place in every select list of the entity's rows: queries,
  reads by key, `GetForUpdate`, read-only queries, `ReloadObject` and `Refresh`. The value never leaves the database, and
  the positional row reads keep their column order. Such a class is read without the generated typed row code. The
  object marks the slot "not granted" (kept beside the object, so nothing is allocated without field access); its
  generated getter throws `SpoFieldNotGrantedException` (`SPO1169`, entity and property, never a value).
  `space.IsGranted(obj, propertyName)` tells a user interface in advance. A slot the code set reads the code's value;
  after the commit, `Rollback`, `ReloadObject` or `Refresh` it is not granted again.
- **No probing.** A query whose filter, order, grouping, projection or aggregate names a read-denied field, and
  `FindObject` over it, is `SPO1169` before anything runs. The in-memory evaluator throws on a not-granted slot instead
  of reading a default, so a query filter that the commit evaluates in memory over such a field fails the commit. The
  original value of such a field was never loaded, so `Original<T>` in a write gate or a saving hook, and
  `GetOriginalValue`, throw `SPO1169` for it, also after the code set the field: a rule on it fails the commit and
  nothing is written, instead of comparing against a default.
- **Write denied.** A commit that writes the field (the code set it on a new object, or changed it on a saved one,
  including a read-denied field) fails with `SpoAccessDeniedException` (`SPO1168`, reason `spo.field-not-granted`)
  inside the transaction and before any statement, like the write gate's built-in rules.
- **Always granted.** The key, the version and the system fields of the base classes; a field access that denies one of
  them is `SPO1170`. So is a read denial of a property whose getter the generator does not implement (a hand-written
  getter or a reference), which could return a default that looks like data.

A system ObjectSpace does not ask the field accesses. Without one, nothing changes: no answer is asked, no slot is
marked and the select lists are the ones before. Not yet covered: read denial of references, leaving not-granted fields
out of what a remote server sends (a later plan), and delayed properties, which will reuse the not-granted state
(step F5e).

## Named global query filters — Available, experimental (card P1.F10.7b, D-128)

A class declares a filter under a name: a static property that returns a `SpoFilter`, marked
`[SpoGlobalFilter("name", CanIgnore = true)]`. The generator records the name, the flag and a delegate to the property;
the model builds each filter once, and one that cannot be built (null, an exception, built for another class) is an
activation error (`SPO1167`). The generator reports a name used twice, a member that is not a static `SpoFilter`
property and an empty name (`SPO0071` to `SPO0073`).

A global filter is part of the one pipeline (`RowScope`), after soft delete and in front of the query-filter seam, so a
query reads `tenant AND companies AND (own filter AND soft delete) AND global filters AND seam filters`, and a keyed read
`key AND companies AND global filters AND seam filters`. It applies to every read of the class: queries, counts,
aggregates, `GroupBy`, paging, `Include`, lazy and batched loads, collections, many-to-many loads, `GetObjectByKey`,
`ReloadObject` and `GetForUpdate`; a hidden row is not there, as for the seam. It does not restrict writes of an object
the ObjectSpace already holds (an update or delete by key takes no global filter), and the seeding `MAX` of a number
series, the administrative calls of number series and the delete guard are not filtered, as for the seam. A class a
global filter restricts is read and written without the generated typed row code.

`query.IgnoreFilter("name")` leaves one named filter out of that query's own rows, for a filter declared with
`CanIgnore = true`; a filter without it is `SPO1166` and an unknown name `SPO1165`. The name is compared with the declared
names and never reaches SQL. What the query loads on the side (`Include`), later queries and keyed loads keep every
filter, and `IgnoreFilter` on a `Join` is refused. The tenant, the company and the registered query filters can never be
ignored by a query; soft delete keeps its own bypass, `IncludeDeleted()`.

Not here: filters with parameters set per query. A filter declared on a base class applies to its derived classes, and
one declared on a derived class restricts only that class's rows (step F2b); the keyed write statements of a derived
class do not yet carry filters declared below the class that owns the table (card P1.F2b.13).

## System ObjectSpace — Available, experimental (card P1.F10.10)

`CreateSystemObjectSpace(reason)` and `CreateSystemObjectSpace(reason, SpoTenantScope)` from the factory are the only way
past the seams, for background work and administration. A system ObjectSpace skips the registered query filters, the
write gates and field access; the named global filters of the classes (D-128) stay, like soft delete. It never passes
tenant isolation: in tenant mode it needs `SpoTenantScope.ForTenant(tenantId)` and sees only that tenant's rows; without
a tenant it cannot be created (`SpoExecutionContextException`). In company mode it sees every company of its tenant (the
company filter is off, and keyed statements carry no company condition, on purpose) unless the scope names companies
(`ForTenant(tenantId, companyIds)`, or `ForCompanies(companyIds)` without tenant mode); a new top-level company-owned row
needs `SetCompanyOf`, since there is no current company. A tenant on a model without tenant mode, or companies without
company mode, is `SPO1171`; a layer with `AllowSystemObjectSpace = false` (the default, D-166) refuses both forms (`SPO1131`); a sink registered with `UseSystemObjectSpaceSink` is told of each successful creation (data layer, kind of scope, cleaned reason, no ids). The reason and
the system mark stay internal to the ObjectSpace for the audit trail (step F15).

`SpoTenantScope.AllTenants` (tenant mode only, else `SPO1171`) is the one scope across tenants, for maintenance reports:
read-only and projections only. Queries that project columns (`Select`), counts and other aggregates run over every
tenant and company; `SpoFilterContext.RowTenant` in a projection selects each row's tenant
(`Select(x => new { x.Id, Tenant = SpoFilterContext.RowTenant })`). It never holds an object: a query of entities,
`GetObjectByKey`, a lazy load, `CreateObject` and `CommitChanges` are `SPO1172`, and every keyed statement or insert is
refused the same way, so no path can write across tenants.

## Security-change notice — Available, experimental (card P1.F10.10)

A class marked `[SpoSecurityRelevant]` (roles, grants and the like; the generator carries the flag on
`EntityMetadata.SecurityRelevant`) has its changes reported to the sinks registered with
`SpoDataLayerOptions.UseSecurityChangeSink(ISpoSecurityChangeSink)`: once per commit or transaction block that inserted,
updated, deleted, restored or purged an object of a marked class, after the transaction committed and before `OnSaved`,
with the ObjectSpace's tenant and the marked classes. Never for a failed or cancelled commit. A sink that throws leaves
the commit standing; its exception joins `SpoAfterCommitException` (`SPO1087`). Step F14 uses it to drop cached
permissions. Not covered: a change of many-to-many link rows alone.

## Activation checks — Available (card P1.F10.10, D-33 rule 10)

A mode or seam the provider cannot enforce fails when the model is bound, before anything is opened
(`SpoCapabilityMissingException`, `SPO1001`): tenant mode and company mode need `TenantPolicy`, registered query filters
and named global filters `RowPolicy`, a registered field access `FieldPolicy`. SQLite, PostgreSQL and SQL Server declare
all three. A named global filter is fixed per model, so it is also rendered for the provider's dialect at activation: one
the provider's stored forms cannot compare exactly (a `decimal` stored as text on SQLite) is `SPO1167` there, not at the
first query. A registered query filter and a field access answer per execution context, so their answers are checked when
an ObjectSpace first asks (`SPO1013`, `SPO1164`, `SPO1170`), not at activation.

## Actor columns

`CreatedBy`, `ModifiedBy` and `DeletedBy` are text columns of 250 characters, stamped from the context's user id:
Built, not declared (card P1.F2.11; the manifest keeps `audit_basics` planned).

With `UseSecurity` and built-in users, every table of a full base class also gets `CreatedById`, `ModifiedById` and
`DeletedById`, nullable `Guid` columns next to the text ones (D-88; `DeletedById` only where soft delete exists). The
commit stamps both from the sealed context: the text column holds the user's key as text, the id column the key itself
(experimental, card P1.F14.2). Switching security on for an existing database scaffolds an additive migration that adds
the columns and keeps the text columns and their data. With `UseSecurity(o => o.ExternalIdentity())` there are **no** id
columns (D-177): the text columns hold the user id the application supplied, and "my rows" filters compare
`SpoFilterContext.UserId` with them; in a built-in model a filter uses `SpoFilterContext.UserKey` and the id column. The
audit trail (step F15) will fill an `actor_id` from the same key; it does not exist yet.

## The sealed context — Available, experimental (card P1.F14.2, D-149, D-177)

With `UseSecurity`, an ObjectSpace takes only a context that the model's security service sealed. The service comes from
`SpoSecurity.Create(definition, factory)`:

- **External identity:** `security.CreateContext(new SpoExternalIdentity { UserId, TenantId, Roles, AllowedCompanyIds })`
  checks the identity with no database call and returns a `SpoSecurityContext`. A blank or over-long (more than 250
  characters) user id, a blank role name, an empty `Guid`, a missing tenant in tenant mode and companies without company
  mode are refused (SPO1296). `Roles` are the supplied names as given, matched ordinally; what they grant is decided by the
  role cards.
- **Built-in users:** `await security.CreateContextAsync(tenantId, userKey, securityStamp, companyId, activeCompanyIds)`
  reads the user in a system ObjectSpace (reason "security context", so the data layer must allow one, D-166) and refuses
  an unknown or inactive user and a stale stamp with one answer (SPO1298), and a company the user may not use (SPO1297).
  It is the server trust boundary for a host that validated a token itself; the lockout check joins with sign-in.
- `WithCompany` and `WithActiveCompanies` only narrow within the companies the context was issued with (SPO1297) and keep
  the handle.
- Any other context (`SpoExecutionContext.Create`, none at all, an application's own implementation, or one sealed by
  another model's service) is refused when the ObjectSpace is created, before any database call (SPO1295). The system
  ObjectSpace is not asked. A model without `UseSecurity` changes in nothing.

The middle tier seals the mapped identity through the security service (card P1.F14.15). Its `UseContextItems` function can add
application items to that sealed context (card P1.F26.45, [remote access](remote-access.md#application-items-on-the-context));
`WithCompany` and `WithActiveCompanies` return a context without them. A local application cannot add items to a sealed context.

## Users, roles and sign-in — Planned (step F14, D-89, D-144)

`UseSecurity(policy, …)` adds, in the optional package `Frelis.SPO.Security`:

- **Users and roles** as persistent classes, extensible by inheritance; role assignments per company; implied roles;
  roles defined in code and seeded per tenant.
- **Rules as data:** access rules with optional `SpoFilter` criteria, protected fields, member grants and named
  operations. **Grants only, default deny:** there are no deny rules.
- **One compiled permission set** per user and company, cached and re-checked inside every commit. It plugs into the
  three seams.
- **Denials that explain themselves:** an access-denied error names the rule, role and scope (D-105 (9)).
- **Sign-in:** password (Argon2id), external logins stored as provider plus id (directory logins too; checking a
  directory password is the host's job, D-105 (8)), authenticator codes, recovery codes and passkeys, ending in one
  sealed execution context. A context not issued by the security service is refused.
- **Hand-off to the web host** in `Frelis.SPO.Security.AspNetCore`.

Two packages are referenced by `Frelis.SPO.Security` only, as recorded security exceptions (D-111): one for Argon2id
and one for passkeys. Admin screens are not part of Frelis SPO. Without `UseSecurity` no table, column or cost is
added.

## How other features meet these rules

| Feature | Rule |
|---|---|
| Associations and lazy loads | Go through the one keyed-load path, so the pipeline covers them (step F5c) |
| Views | Hidden tenant and company columns; rules on a view fail closed (step F19) |
| Raw SQL | Refused where it would bypass isolation or filters unless explicitly accepted, then recorded (steps F21, F22) |
| Bulk statements | Always through the pipeline; no switch to turn it off (step F22) |
| Sequential numbers, indexes | Tenant and company lead the series and the index (step F8) |
| Cache | Tenant and company values are parameters, never part of a cached SQL text (steps F6b, F6) |
| Encryption keys | Bound to tenant, company, field and row (step F16) |

## Not offered

Deny rules; client-side row filtering; a tenant catalog or sign-up flow; admin screens; an LDAP client.
