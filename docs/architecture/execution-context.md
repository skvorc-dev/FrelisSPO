# Execution context and per-source operation

**Status: tested** on SQLite, PostgreSQL and SQL Server: the context is immutable, built once,
checked when an ObjectSpace is created, and travels with the ObjectSpace; tenant mode, company mode, named global query filters
and the three security seams all read it.

 See also: [ObjectSpace](objectspace.md), [migrations](migrations.md).

## Shape

| Member | Type | Meaning |
|---|---|---|
| `TenantId` | `Guid?` | The tenant the work is for; required in tenant mode |
| `CurrentCompanyId` | `Guid?` | The company new top-level company-owned rows get; required in company mode |
| `ActiveCompanyIds` | `IReadOnlySet<Guid>` | The companies reads see; always includes the current company |
| `UserId` | `string?` | The user as text, the same text as the "by" columns |
| `Roles` | `IReadOnlySet<string>` | The user's roles, compared ordinally (case-sensitive) |
| `IsSystem` | `bool` | True only inside an ObjectSpace from `CreateSystemObjectSpace` |
| `SecurityVersion` | `long` | A cache key for the permission set of users and roles; 0 without it |
| `TryGetItem<T>` | | Extra items by case-sensitive key; a value of another type is "not found" |

```csharp
var context = SpoExecutionContext.Create(b =>
{
    b.TenantId = tenantId;
    b.CurrentCompanyId = companyId;      // also added to ActiveCompanyIds
    b.ActiveCompanyIds.Add(otherCompanyId);
    b.UserId = "alice";
    b.Roles.Add("accountant");
    b.SetItem("region", "eu");
});
using var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });
```

Rules:

1. **Immutable.** `Create` copies every value into frozen sets and a frozen item dictionary; changing the builder or a
   source collection afterwards does not show. A mutable object stored as an item is kept by reference: treat it as
   read-only. `Guid.Empty` as a tenant or company and a blank role are refused when the context is built.
2. **One instance per ObjectSpace.** The ObjectSpace keeps the instance it was created with for its whole life; hooks
   (`SpoSavingContext.ExecutionContext`, `SpoDeletingContext.ExecutionContext`) and events see the same instance.
   Values a later filter reads are read once, when the ObjectSpace is created.
3. **Checked when an ObjectSpace is created** (`SpoExecutionContextException`, nothing is created): tenant mode needs
   `TenantId` (SPO1144); company mode needs `CurrentCompanyId` (SPO1145) and it must be one of `ActiveCompanyIds`
   (SPO1146; a context built with `Create` always passes this, an application's own implementation may not). The
   modes are tenant and company mode. The message names the member, never a value.
4. **`IsSystem` cannot be forged.** The builder has no setter for it. The factory's `CreateSystemObjectSpace` gives its
   ObjectSpace a system context of its own. A context that says `IsSystem` anywhere else, whether an application's own
   implementation or the context taken from a system ObjectSpace and passed to an ordinary one, is refused (SPO1147).
5. **One-time break on the alpha line**: the string `TenantId` and `CompanyId`, the public constructor,
   the init setters and `SetItem` on a built context are gone. The interface was experimental.

Over the middle tier no item of a client reaches the server: the server's `UseContextItems` adds them to each request's context, and the
shared ones reach the client's context read-only ([remote access](remote-access.md#application-items-on-the-context)).

What reads the context: tenant and company stamping and filters, the three seams, named global filters,
the "by" columns, audit entries, encryption key binding, and the choice of database when a data layer is resolved per
tenant. With users and roles the security service issues the context. See
[security and tenancy](security-and-tenancy.md).

## Per-source operation

The same `SpoModel` (activated once, provider-bound) serves many databases: `ApplyMigrations(connectionString)` upgrades
one source, and the read-only `GetMigrationStatus(connectionString)` reports, **without writing anything**, the state of one
source: the overall state (`Empty`, `NotUnderMigrations`, `Current`, `Pending`, `ModelAhead`, `Newer`, `ChecksumMismatch`)
and, per stream, the current version, the latest version and the number of pending migrations. A host loops over its tenant
sources itself.

The context is passed explicitly, never ambient: there is no static, no `AsyncLocal` and no `HttpContext` lookup, so
background work creates its context in code. It carries identity and roles, not permissions.
