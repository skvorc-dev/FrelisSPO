# Execution context and per-source operation

**Status: tested** on SQLite, PostgreSQL and SQL Server (cards P1.F10.1–P1.F10.11, D-88): the context is immutable, built once,
checked when an ObjectSpace is created, and travels with the ObjectSpace; tenant mode, company mode, named global query filters
and the three security seams all read it.

Sources: D-33, D-36, D-59, D-64, D-68, D-72, D-79, D-88, D-98, D-129, D-142, step file P1-F10,
[ObjectSpace](objectspace.md), [migrations](migrations.md).

## Shape (card P1.F10.1)

| Member | Type | Meaning |
|---|---|---|
| `TenantId` | `Guid?` | The tenant the work is for; required in tenant mode |
| `CurrentCompanyId` | `Guid?` | The company new top-level company-owned rows get; required in company mode |
| `ActiveCompanyIds` | `IReadOnlySet<Guid>` | The companies reads see; always includes the current company |
| `UserId` | `string?` | The user as text, the same text as the "by" columns |
| `Roles` | `IReadOnlySet<string>` | The user's roles, compared ordinally (case-sensitive) |
| `IsSystem` | `bool` | True only inside an ObjectSpace from `CreateSystemObjectSpace` |
| `SecurityVersion` | `long` | A cache key for the permission set of step F14; 0 without it |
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
   modes themselves arrive with cards P1.F10.3a and P1.F10.5. The message names the member, never a value.
4. **`IsSystem` cannot be forged.** The builder has no setter for it. The factory's `CreateSystemObjectSpace` gives its
   ObjectSpace a system context of its own. A context that says `IsSystem` anywhere else, whether an application's own
   implementation or the context taken from a system ObjectSpace and passed to an ordinary one, is refused (SPO1147).
5. **One-time break on the alpha line** (D-64, D-98): the string `TenantId` and `CompanyId`, the public constructor,
   the init setters and `SetItem` on a built context are gone. The interface was experimental.

Over the middle tier no item of a client reaches the server: the server's `UseContextItems` adds them to each request's context, and the
shared ones reach the client's context read-only (card P1.F26.45, [remote access](remote-access.md#application-items-on-the-context)).

What reads the context in later cards: tenant and company stamping and filters, the three seams, named global filters,
the "by" columns, audit entries, encryption key binding, and the choice of database when a data layer is resolved per
tenant (D-129). With users and roles (step F14) the security service issues the context. See
[security and tenancy](security-and-tenancy.md).

The sections below record the first design (card CTX-01); where they disagree with the shape above, the shape wins.

## Purpose

A host that serves many requests (a SaaS web API, a middle tier) opens an ObjectSpace per request, possibly on a database it chose for
that request, and wants later extension points (before-save hooks, an authorizer, row policies) to know **who is asking and for whom**.
This note fixes the shape of that information and how it travels. Nothing here filters or authorizes anything yet.

## Decisions

1. **`ISpoExecutionContext` lives in Abstractions** (`Frelis.SPO.Abstractions.ObjectSpace`). Tenant and companies are `Guid`s since
   P1.F10.1; the user stays text. `null` means "not set", which is a legitimate state (a system job has no user).
2. **An extensible item bag**, typed by key: `bool TryGetItem<T>(string key, out T? value)` on the interface (read-only for consumers),
   filled with `SetItem` on the builder. Keys are case-sensitive and unique; a value of another type than requested is "not found",
   never a cast exception. Companion repositories put their own data here (a request ID) without Frelis SPO knowing it.
3. **`SpoExecutionContext`** is the default implementation, built with `Create` and immutable, plus a shared `Empty` instance.
4. **Passed explicitly, never ambient.** `SpoModel.OpenObjectSpace(ISpoExecutionContext)` (a provider that owns its connection source,
   S-42/D-59) and `OpenObjectSpace(string connectionString, ISpoExecutionContext)`. No static, no `AsyncLocal`, no `HttpContext` lookups:
   background work (a hosted service, a queue consumer) creates a context explicitly, so it is visible in code what a job runs as.
5. **Exposed read-only:** `ISpoObjectSpace.Context`. It is a default interface member returning `SpoExecutionContext.Empty`, so existing
   implementations keep compiling. Later hooks read it from the object space they run in: SAVE-01 (before-save), AUTH-01 (authorizer),
   D-33 row policies.
6. **Without a context the behaviour is unchanged**, and `Context` is the **empty context, never null**: every property null, no items.
   Hooks never need a null check, and "no context passed" and "empty context passed" are deliberately the same thing; a policy that
   must refuse anonymous work checks `UserId is null` and decides.
7. **Per-source operation.** The same `SpoModel` (activated once, provider-bound) serves many databases: `ApplyMigrations(connectionString)`
   (CTX-01 only documents it; MG-07 built it) upgrades one source, and the new read-only
   `GetMigrationStatus(connectionString)` reports, **without writing anything**, the state of one source: the overall state (`Empty`,
   `NotUnderMigrations`, `Current`, `Pending`, `ModelAhead`, `Newer`, `ChecksumMismatch`) and, per stream, the current version, the latest
   version and the number of pending migrations. A host loops over its tenant sources itself.

## Not in this note's scope (companion-repository inputs, text only)

- **MiddleTier resolver (tenant → source).** The middle tier owns a resolver `tenant → connection source` (a connection string, or a
  provider with its own source per D-59), calls `OpenObjectSpace(source, context)` per request, and uses `GetMigrationStatus` /
  `ApplyMigrations` per source for rollouts. Frelis SPO supplies no catalog of tenants and no cache of opened sources.
- **Authorization.** The query filter, write gate and field access seams (step F10) receive the context; the context carries
  identity and roles, not permissions.
- **Row policies and tenant filters** (D-33) read `Context.TenantId`, `CurrentCompanyId` and `ActiveCompanyIds`; they are separate cards. A declared policy the provider
  cannot enforce stays an activation error (security.md), never a silent no-op.

## Tests

The builder, immutability, `Empty`, items of several types, copied role and company sets, the checks at creation (tenant, company,
system) and that only the factory's system ObjectSpace has a system context (unit tests); the same instance in hooks and events. The context round-trips to the object space on both entry points; two object spaces with different contexts do not leak into each other;
the default path exposes the empty context and behaves as before; migration status on a fresh, a current and a pending database, a
database that is not under migrations and a newer one, on both providers, and it writes nothing.
