# Security

<!-- spo-feature: security_rules -->
Available since `0.1.0-alpha.5`. Current pre-release: `0.1.0-alpha.10`.

`Frelis.SPO.Security` adds role-based access control, row-level criteria, protected fields, named operations, and sealed execution contexts to
a Frelis SPO model. Every rule is enforced inside the ORM before SQL runs and inside every commit transaction; unsealed contexts are refused
with `SPO1295`.

> **Experimental.** This page covers rules, roles, protected fields, named
> operations, sealed contexts, audit access, and middle-tier integration in both **external identity mode** and **built-in mode**.
> Built-in sign-in (passwords, user service, second factors, passkeys, and first-administrator onboarding) has been available since
> `0.1.0-alpha.6`. The tests run on SQLite, PostgreSQL and SQL Server.

---

[Password policy and hashing](password-policy.md) and [built-in user administration](user-administration.md) describe the built-in credential and administration layers. The [built-in sign-in](sign-in.md) guide covers the host hand-off and continuation. Configure [authenticator and recovery codes](authenticator.md) when the tenant requires a second factor. The [passkey guide](passkeys.md) covers discoverable sign-in and WebAuthn enrollment.

## Modes and wiring

Enable security on the model builder with `UseSecurity`:

```csharp
var definition = new SpoModelBuilder()
    .AddModule<SalesModule>()
    .UseTenantMode()
    .UseCompanyMode()
    .UseSecurity(o =>
    {
        // Choose external identity mode (omit for built-in mode with SpoUser tables):
        o.ExternalIdentity();

        // Optional: how long a tenant's security version and user stamp are trusted before re-reading (default: 2 s).
        o.SecurityRefreshInterval(TimeSpan.FromSeconds(2));

        // Optional: bound for each of the permission and user caches (default: 4096).
        o.PermissionCacheSize(4096);

        // Protect sensitive fields in code (fail closed even before seeding).
        o.ProtectField<Invoice>(i => i.UnitCost);

        // Define code roles (seeded idempotently; immutable as data).
        o.Roles(r =>
        {
            r.Add("Sales.Clerk")
                .Allow<Invoice>(SpoOperations.Read | SpoOperations.Create | SpoOperations.Write, i => i.Amount < 10_000m)
                .AllowOperation("invoices.submit");

            r.Add("Sales.Manager")
                .Implies("Sales.Clerk")
                .Allow<Invoice>(SpoOperations.All)
                .AllowField<Invoice>(i => i.UnitCost, SpoOperations.Read | SpoOperations.Write)
                .AllowOperation("invoices.approve");
        });
    })
    .Define();
```

Create the security service once per data-layer factory:

- **With `Frelis.SPO.Hosting`**: call `services.AddSpoSecurity()` alongside `services.AddSpo(...)`. This registers `ISpoSecurity` as a
  singleton bound to the default data layer and wires `ISpoAuditAccess` through `SpoSecurity.CreateAuditAccess` so reading the audit trail needs the
  named operation `spo.audit.read`, and decrypting its protected values needs `spo.audit.decrypt`.
- **Without Hosting**: call `var security = SpoSecurity.Create(definition, factory);`. Use `SpoSecurity.CreateAuditAccess(security)` to supply the audit access adapter.

`UseSecurity` automatically registers the security module's tables (`spo_role`, `spo_role_implies`, `spo_access_rule`, `spo_protected_field`,
`spo_member_grant`, `spo_operation_grant`, `spo_security_version`, and in built-in mode `spo_user`, `spo_user_role`, `spo_user_company`)
plus the query filter, field access, write gate, and security data hooks. Since `0.1.0-alpha.7`, audit reads use the same ObjectSpace's row and field permissions. A separate audit permission is still required. Class history is visible only when every row of that class is readable, and withheld fields remain masked. See [audit](audit.md#reading-decrypting-purging-reconstructing-reverting-and-custom-entries).

---

## External identity mode vs. built-in mode

### External identity mode (`o.ExternalIdentity()`)

Use external mode when the application signs users in itself (OIDC, SAML, JWT, Windows authentication) and hands the resulting identity to
Frelis SPO:

```csharp
var context = security.CreateContext(new SpoExternalIdentity
{
    UserId = principal.FindFirstValue("sub")!,
    TenantId = tenantId,
    Roles = ["Sales.Clerk"],
    AllowedCompanyIds = [companyA, companyB],
    // Optional: per-company roles instead of applying Roles to every allowed company.
    // CompanyRoles = new Dictionary<Guid, IReadOnlyCollection<string>> { [companyA] = ["Sales.Manager"], [companyB] = ["Sales.Clerk"] },
}, companyA);
```

- **No user table**: `spo_user`, `spo_user_role`, and `spo_user_company` are not added to the model. Actor audit columns (`CreatedBy`,
  `ModifiedBy`, `DeletedBy`) store the supplied `UserId` string (at most 250 characters).
- **Unknown role names**: matched ordinally against the tenant's roles; an unknown name grants nothing, raises no error, and emits a trace event.
- **Trust boundary**: `CreateContext` trusts the `UserId`, `TenantId`, `Roles`, `CompanyRoles`, and `AllowedCompanyIds` passed by the
  application. Verifying tokens, rotating sessions, and revoking access are the application's responsibility.

### Built-in mode (default)

Omit `o.ExternalIdentity()` to store users (`SpoUser`), per-company role assignments (`SpoUserRole`), and company memberships
(`SpoUserCompany`) in the database:

```csharp
var context = await security.CreateContextAsync(tenantId, userKey, securityStamp, cancellationToken: ct);
context = context.WithCompany(companyA);
```

- `CreateContextAsync` loads `SpoUser`, requires `IsActive == true`, loads the user's `SpoUserCompany` rows as `AllowedCompanyIds`, and
  seals the user's current `SecurityStamp` into the context handle.
- If `IsActive` becomes `false`, the user's `SecurityStamp` rotates, or a role/company assignment changes, any open context carrying the old
  stamp is refused with `SpoSecurityContextExpiredException` (`SPO1311`) at its next write (a commit, a set statement such as `ExecuteUpdate`, or a raw
  write) and at the first database call of a new ObjectSpace. An ObjectSpace that is already open can go on reading with the rules it loaded, so keep it
  short-lived; close it when you end a user's access.
- **Trust boundary**: `CreateContextAsync` requires the authenticated user key and its current security stamp. Built-in password, second-factor and passkey
  sign-in (since `0.1.0-alpha.6`, see [built-in sign-in](sign-in.md)) obtains a sealed context from verified credentials.
- `RegenerateRecoveryCodesAsync` returns `SpoRecoveryCodesResult`. Regeneration rotates the stamp. The result carries the codes and a fresh context for the same user, tenant and company selection when available. If issuing the fresh context fails after the commit, the result still carries the codes and `Context` is null.

#### What is built, and what the host still does

Built since `0.1.0-alpha.6`: users, roles and company memberships in the database; their administration; password, external, second-factor,
authenticator, recovery-code and passkey sign-in; security stamps and `CreateContextAsync`. Since `0.1.0-alpha.7`: the ASP.NET Core middleware in built-in mode (below) and the middle tier's
stamp check. Not built yet:

- **Screens.** There are no built-in sign-in or user administration screens; the package provides the services, the host the UI.

### ASP.NET Core in built-in mode

Available since `0.1.0-alpha.7`.

`Frelis.SPO.Security.AspNetCore` also hands a built-in user to the request. Configure `BuiltInIdentity` instead of `ExternalIdentity`
(configuring both, or neither, throws at `AddSpoAuthentication`), and place `UseSpoAuthentication()` after `UseAuthentication()`:

```csharp
services.AddSpoAuthentication(o =>
{
    o.BuiltInIdentity(SpoBuiltInIdentity.FromPrincipal);   // or your own map from the principal
    o.SelectCompany(http => Guid.TryParse(http.Request.Headers["X-Company"], out var id) ? id : null);
});
```

On every request the middleware calls `CreateContextAsync(tenantId, userKey, securityStamp, ...)` with the mapped `SpoBuiltInIdentity`, like
ASP.NET Core Identity's security stamp validation does for its cookie. The call reads the user from the database every time, so deactivating or
locking a user, or anything that rotates the stamp, ends the session on its next request. The temporary lockout after failed passwords
ends no session ([lockout](sign-in.md#lockout-and-continuations)).

| Outcome | Status |
|---------|--------|
| The map returns `null` (no usable identity) | 401 |
| Unknown or inactive user, user locked by an administrator, stale stamp, refused tenant (`SPO1298`, `SpoSecurityException`, `SpoSecurityContextExpiredException`) | 401 |
| A company the user does not belong to (`SelectCompany`, `SelectActiveCompanies`) | 403 |

Apply the middleware only to the endpoints that need a user. An anonymous request has no mapped identity, so a global `UseSpoAuthentication()`
answers 401 before a sign-in or continuation endpoint can run and issue a cookie. Use your built-in security model as `definition` and register the layer settings in [configuration](configuration.md). With HTTPS configured, branch the middleware around the sign-in endpoint as follows. Implement the sign-in handler using the [credential and cookie example](sign-in.md).

```csharp
using Frelis.SPO.Hosting;
using Frelis.SPO.Security;
using Frelis.SPO.Security.AspNetCore;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;

var builder = WebApplication.CreateBuilder();
builder.Services.AddSpo(definition, builder.Configuration);
builder.Services.AddSpoSecurity();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
});
builder.Services.AddSpoAuthentication(o => o.BuiltInIdentity(SpoBuiltInIdentity.FromPrincipal));

var app = builder.Build();
app.UseAuthentication();
app.UseWhen(http => http.Request.Path.StartsWithSegments("/api"), api => api.UseSpoAuthentication());
app.MapPost("/signin", () => "signed in");          // anonymous: reachable, no SPO context
app.MapGet("/api/orders", () => "orders");       // protected: 401 without a signed-in user
```

Anything that resolves `ISpoObjectSpace` for a user belongs under the branch. A test of this layout is `SignInEndpointStaysReachableWhenMiddlewareCoversOnlyProtectedPaths`.

The next delegate never runs after a refusal. A 401 lets the host's cookie scheme challenge or sign out. Without `SelectCompany` no company
is selected; the middleware does not guess one for a built-in user. External mode keeps answering 403 for every refusal.

Since `0.1.0-alpha.7`: `SpoSecurityContext.SecurityStamp` is the stamp read when the context was issued (null for an external identity). The host puts it into its
protected cookie with `SpoBuiltInIdentity.FromContext(context)!.ToClaims()`; see
[built-in sign-in](sign-in.md#token-or-cookie-issuance-belongs-to-the-host). It is not a credential on its own, but keep it out of logs and URLs.
Sign-in endpoints, cookie issuance and request limits stay the host's.

### Sealed contexts (`SPO1295`)

With `UseSecurity` enabled on a model, every non-system ObjectSpace requires a `SpoSecurityContext` sealed by that model's security service.
Passing `SpoExecutionContext.Create(...)`, a context sealed for a different model, or no context fails closed with
`SpoExecutionContextException` (`SPO1295`) before any database connection is opened.

### Local application items

`SpoSecurityOptions.ContextItems` lets the application supply items when its local security service issues a context.
The synchronous callback runs once per issuance after the identity and initial company selection are validated.

```csharp
builder.UseSecurity(o =>
{
    o.ExternalIdentity();
    o.ContextItems((context, items) =>
    {
        if (context.CurrentCompanyId is { } company)
            items.SetItem("app.company", company);
    });
});

// The host has verified this identity, for example from a token.
var identity = new SpoExternalIdentity
{
    UserId = "user-42", Roles = ["Sales.Clerk"], AllowedCompanyIds = [companyA, companyB],
};
var context = security.CreateContext(identity, companyA, [companyB]);
if (context.TryGetItem<Guid>("app.company", out var selectedCompany))
    Console.WriteLine(selectedCompany);
```

Use the company-selection overload of `CreateContext` or the company arguments of `CreateContextAsync` when an item depends on the scope.
`WithCompany` and `WithActiveCompanies` drop application items without running the hook again. The middle tier uses its
[own request hook](middle-tier.md#application-items-on-the-context).

Keys are ordinal and case-sensitive, at most 128 characters, and the `spo.` prefix is reserved in every case.
Items accept the [shared middle-tier types](middle-tier.md#application-items-on-the-context).
Sets are frozen when set. Read them as `IReadOnlySet<T>` in both local and remote hooks.
The context accepts up to 64 items and 64 KiB of item JSON. An invalid key or value throws `SpoSecurityException` (`SPO1394`).
Exceeding either limit throws `SPO1395`. The errors omit item keys and values.

---

## Roles, rules, protected fields and named operations

- **Code roles**: declared via `o.Roles(...)` and seeded idempotently with `await security.SeedRolesAsync(tenantId, ct)` (also auto-seeded
  once per tenant on first async use). Code roles are immutable as data: attempts to edit, delete, or repoint their rules or implied edges
  are rejected (`SPO1301`–`SPO1303`). Role names differing only by case are refused at build time.
- **Data roles**: managed at runtime with [`ISpoRoleService`](#administer-data-roles) in either identity mode.
- **Rules** are purely additive (grants only, no deny rules); multiple rules for the same class and operation combine with logical OR.
- **Row-level criteria**: stored as `SpoFilter` JSON with the rule. A rule whose criteria cannot be parsed or references a
  removed field grants nothing, is reported by `security.CheckRulesAsync(...)`, and emits `SpoTraceEvent.SecurityRuleBroken`.
  Criteria with an empty list (`"value": []`) count as unreadable too, although a [saved filter](filters.md) may hold one: under `not` it would
  grant every row.
- **A rule uses only fields of its own class.** Criteria that read through a reference (`x => x.Category.Region == "north"`) are refused with
  `SPO1649`: a rule in code at `SpoSecurity.Create`, a data rule when it is saved. A data rule of that kind stored by an earlier version keeps
  its class closed for the role's users (`SPO1649`, naming role, class and path) until it is changed; `CheckRulesAsync` reports it as
  `CriteriaReferencePath`. A registered `ISpoQueryFilter` with a path fails the read with the same code, and a
  [global filter](filters.md#named-global-query-filters-spoglobalfilter) with one is refused at model activation. Paths work in [queries](querying.md#reference-paths), not in row rules.
  Comparing the reference itself (`x.Category == null`) is a field of the class.
- **Base and derived classes.** A grant on a base class covers its derived classes, with its criteria. A grant on a derived class alone shows
  no rows, because the derived class also gets the filter of its base class: grant the operation on the base class.
- **Views** are read through their own grant: see [Views](#views).
- **A Write rule holds for the old and the new values.** A change is allowed only when the row matched the rule before it and matches it after
  it, so a user can neither take over a row outside the rule nor move one out of it.
- **A reference to a row the user cannot see.** It loads as empty. A change of other fields of such an object is saved when the rules allow
  it, and the stored reference stays as it is. Setting a reference to a row the user cannot read is refused (`SPO1168`).
- **Protected fields**: declared in code (`o.ProtectField<T>(...)`) or in a row of `spo_protected_field`. Code protections fail closed even
  before seeding and walk the inheritance chain. A protected field requires a field grant (`AllowField`) for `Read` and/or `Write`; otherwise reads
  throw `SpoFieldNotGrantedException` (`SPO1169`) through a guarded getter and writes throw `SpoAccessDeniedException` (`SPO1168`). Use the [guarded getter](security-seams.md#3-field-access-ispofieldaccess) for values that can be withheld. `SpoUser.SecurityStamp` is
  always withheld from non-system reads, omitted from subject exports, and excluded from audit values.
- **Named operations**: lowercase names (`a-z`, `0-9`, `.`, `_`, `-`, max 128 chars) granted via `AllowOperation(...)`,
  checked via `await security.HasPermissionAsync(context, "invoices.approve", ct)`. Administrative roles hold every
  valid named operation. The built-in names are constants of `SpoSecurityOperations`:
  - `security.manage` — delegated management of security data within the holder's company.
  - `spo.audit.read` — reading audit rows through `ISpoAuditAccess`.
  - `spo.audit.decrypt` — decrypting protected values in audit rows.
  - `spo.impersonate` — acting for another user in the audit trail.
  - `privacy.export`, `privacy.erase`, `privacy.restrict`, `privacy.policy` — the operations of [privacy requests](privacy-requests.md).

---

### Administer data roles

`AddSpoSecurity()` registers `ISpoRoleService`. Without dependency injection, use
`SpoSecurity.CreateRoleService(definition)`. Open a local, persistent ObjectSpace for the caller and tenant.
`GetRoles` lists role snapshots; `GetRole` looks up an exact name. To edit, keep the `Id` and `Version`
from the snapshot and pass the whole edited record to `SaveRole`. Use a null `Id` to create a role.
`SaveRole`, `DeleteRole`, and `SetFieldProtected` stage changes for the caller to commit. `DeleteRole` removes the role and its rules and links
in both identity modes. With built-in identity it also removes the role’s stored user assignments. A stale version
is a concurrency conflict: reload and review before retrying. An unchanged save writes nothing, and
code-defined roles cannot be edited. Deletion also removes assignments to the data role.

`Problems` describes unusable stored grants without exposing raw criteria. These grants are left untouched
unless `SaveRole` is called with `removeProblems: true`; editing the `Problems` list itself has no effect.
`GetProtectedFields` returns the field number even when it cannot resolve the field name.

Nested and remote ObjectSpaces are not accepted. For a remote UI, register a [named server action](middle-tier.md#members-it-refuses):
accept the edited role snapshot as the action input, resolve `ISpoRoleService` on the server, and call
`SaveRoleAsync` with the action's local ObjectSpace and cancellation token. Let the action pipeline commit
under the caller's identity; do not open a system ObjectSpace for this action.

A security manager of the whole tenant may reactivate an account that holds `security.manage`; the right in one company is not enough.
Only an administrator may touch an administrator's account.
`ISpoUserService.RemoveCompany` uses the same rights as `AllowCompany`.

### Views

New and experimental. A role reads a [view](views.md) when it has a grant for it. Without one the view is refused (`SPO1168`), also when the
user may read every class behind it. An administrative role reads every view.

```csharp
builder.UseSecurity(o => o.Roles(r => r.Add("Sales.Reader")
    .Allow<Invoice>(SpoOperations.Read)
    .AllowView<InvoiceOverview>(v => v.Total > 0)));
```

A role stored as data uses a row of `spo_access_rule` with the view's ID as `EntityId`, `SpoOperations.Read`, and optional criteria on the view's fields.

**What a grant shows** depends on what the view declares:

| The view | Rows a user with a grant sees |
|----------|-------------------------------|
| declares nothing | All rows of the view that match the criteria, but only when the user may read **every row** of **every class the view reads**. If one of those classes is restricted, also by a rule on a class above or below it in its hierarchy, the view is empty. |
| has `[SpoViewFilter]` | The rows the view's filter and the criteria allow. The user needs no right to the classes behind it, because the view declares what it shows. |
| has `[SpoViewUnrestricted]` | Every row. Only a role in code may grant it, without criteria. |

- **Criteria only narrow.** They never show a row that the sources of the view would not.
- **Protected fields** of the classes behind a view stay protected: the user needs the field grant and the right to read its class.
  `[SpoViewUnrestricted]` is the declared exception.
- **Tenant, company and soft delete** apply as without security. When the view starts from a company-owned class, a grant counts in the
  companies where the role is held.
- **Read only.** A view rule with another operation, and a member grant on a view, are refused when saved (`SPO1650`). A data rule cannot name a
  `[SpoViewUnrestricted]` view. A view that the application created itself can be granted only when it declares `[SpoViewFilter]` or
  `[SpoViewUnrestricted]`, because Frelis SPO does not know what it reads. A stored row that breaks these limits grants nothing and
  `CheckRulesAsync` reports it as `ViewRuleNotAllowed`.
- **Middle tier.** A remote ObjectSpace has no views, so a view grant has no effect for a remote client. Code on the server that runs as the
  user, such as a server action, uses the grant.

### Secret-field exclusions

The generator refuses a persistent `[SpoField]` property on a `[SpoSecurityRelevant]` entity or its descendants when the property name ends in `Hash`, `Secret`, `Token`, `Stamp`, `Key`, `Salt` or `Code` (case-insensitive) without export exclusion (`[SpoExportExclude]`) and `[SpoAuditExclude]`. On a class without a persistent parent, `[SpoGdpr(ExportExclude = true)]` is accepted instead of `[SpoExportExclude]`; a derived class and its inherited fields need `[SpoExportExclude]`, because model activation refuses `[SpoGdpr]` on any class of an inheritance hierarchy (`SPO1336`). `SPO0201` also applies to a persistent field explicitly marked `[SpoSecret]`, regardless of its name or class. An ordinary compiled ancestor is checked where security relevance is introduced: the generator checks its inherited fields in the build of the class that becomes security-relevant. An ancestor that is already security-relevant was checked in its own build.

For example, `SpoUser.SecurityStamp` carries both exclusions so derived data subjects cannot export its value and audit rows omit it. Exclusions on complex value properties also apply to every flattened member column. A reviewed non-secret field with a matching suffix may carry `[SpoSecretFieldExemption("Non-secret configuration digest")]` instead. The reason must be non-empty. For an inherited non-secret field, put `[SpoSecretFieldExemption(nameof(RecoveryCode), "Reviewed non-secret application code")]` on the derived class where security relevance is introduced. To protect a real inherited secret, add the runtime exclusions in its declaring library and rebuild it. An exemption does not change any field access, export or audit behavior. For a GDPR-protected field on a class outside an inheritance hierarchy, specify `ExportExclude = true` on `[SpoGdpr]`; combining it with `[SpoExportExclude]` is invalid.

## Enforcement and "may I" checks

- **Reads (`SecurityQueryFilter`)**: a direct read of a class with no read grant throws `SpoAccessDeniedException` (`SPO1168`, reason
  `spo.type-not-granted`) before any SQL runs. When a criteria rule grants read, queries, keyed loads, paging, streaming, and soft-deleted
  row probes apply the filter in SQL so hidden rows behave as missing. References and `Include`s to ungranted classes load `null` instead
  of failing the parent query.
- **Writes (`SecurityWriteGate`)**: every insert, update, soft delete, hard delete, restore, and purge is checked per row company against
  the compiled permission set. `Restore` and `Purge` use their own grants and criteria. A restore that also saves field changes needs
  `Write` on both the original and new values, and every non-null reference must be readable. Soft deletes that also save field changes
  are checked as updates. Application query filters receive `Update` for a restore and `Delete` for a purge. Denials throw
  `SpoAccessDeniedException` (`SPO1168`) with a structured `SpoDenialExplanation` carrying stable reason codes and never field values.
  `ExecuteUpdate` needs the `Write` grant and `ExecuteDelete` the `Delete` grant: when no active company grants it, the call is refused
  (`SPO1168`, `spo.type-not-granted`) instead of changing no rows. A bulk purge (`OnlyDeleted().ExecuteDelete(purge: true)`) is decided by
  the `Purge` grant: it removes only the rows the purge rules of the active companies grant and is refused when none grants it.
- **Company on the change entry** (since `0.1.0-alpha.7`): a public `ISpoWriteGate` reads `change.CompanyId` (the target company) and `change.OriginalCompanyId` (the company before an update, delete, restore or purge) from the `SpoChangeEntry`. Both are null outside company mode and for a class without a company, and equal what the security package's own gate decides on.
- **Pre-flight checks (`CanAsync`)**: call `await security.CanAsync(context, SpoOperations.Delete, typeof(Invoice), ct)` (or pass a loaded
  instance) to ask the same compiled permission set whether an operation is allowed before offering a command.
  A read check on a derived class applies the grants of every class up to the root. When given an object, it applies each level's criteria too. The security-management grant follows the same security-class read rules as a query.

---

## Delegated security management and revocation invariants

- **Company-scoped management**: holding `security.manage` (or an administrative role) in company A lets a caller manage security
  rows belonging to company A only. Tenant-wide rows (empty company) require the right for the empty company. Updates are checked on both
  the original and new values of `Role`, `ImpliedRole`, and company so a row cannot be moved into or out of a company without rights on both
  sides (`SPO1306`, `SPO1307`). Only an administrative role may grant/revoke administrative roles or modify administrative users and
  protected fields. Assigning or implying a role that carries `security.manage`, directly or through implied roles, needs an
  administrative role too. A holder of `security.manage` can give themselves any other role, so trust it like the rights it can hand out.
- **Keep two administrators.** Nothing stops the last administrator from being deactivated or locked. To recover, open a system
  ObjectSpace on the server and activate or unlock the user, or give another user the administrative role.
- **The right comes first**: without it, a change of security data is rejected with `SPO1306` before any check that reads or compares
  stored data, so the codes about stored roles and rows (`SPO1301`–`SPO1304`, `SPO1310`, `SPO1346`, `SPO1347`) are answered only to a
  caller who holds the right, and to a system ObjectSpace.
- **Revocation invariants**: `SpoUserRole.User` and `SpoUserCompany.User` are immutable after insert (`SPO1346`); caller-supplied
  `SecurityStamp` edits never suppress automatic stamp rotation; `SpoSecurityVersion.Counter` only grows and its row cannot be deleted
  (`SPO1347`); deleting a role or assignment rotates the affected user's stamp.

---

## Cache, refresh and commit re-check

Compiled permission sets are immutable and cached per `(tenant, user, company, securityVersion, stamp/roles)`.
`PermissionCacheSize` bounds the compiled sets and the built-in user observations separately. Both give recently used entries
a second chance during eviction.

- **Reads**: each process trusts its observed tenant `SpoSecurityVersion` and built-in user `SecurityStamp` for `SecurityRefreshInterval`
  (default 2 seconds). Local commits that change security data evict that tenant's permission sets and user observations immediately.
- **Writes**: inside the transaction of every commit with work, before the write gate runs, and of every set statement (`ExecuteUpdate`, `ExecuteDelete`) and raw write, the runtime re-checks the tenant's stored
  `SpoSecurityVersion` (and user stamp in built-in mode) under a shared lock so a write never commits against stale rules.
  On a named data layer the security data is read on another connection without a lock: a rule changed in the last moments of the write can be missed.
- **Change rights through objects.** The version and the stamp are raised by the hooks of a commit. `ExecuteUpdate` and `ExecuteDelete` run no
  hooks, so on roles, rules, grants, assignments, logins and settings they are refused with `SPO1168` in a system ObjectSpace too, also with
  `WithoutHooks()` (without it, a class with hooks is refused with `SPO1177` first). Of a user, a system set statement may change fields that decide neither access nor the sign-in name, such as `DisplayName`.
  Raw SQL that you run on these tables raises neither, and until both are raised running processes go on with the old rights. Run such a script
  while the application is stopped, or raise the counter of the tenant in `spo_security_version` and change the `SecurityStamp` of the affected users in the same transaction.

---

## Middle tier

When a served model has `UseSecurity`:

- The middle tier **never** calls `SpoExecutionContext.Create` itself. On every request (`session`, `read`, `scalar`, `commit`, `outcome`,
  `permissions`, `action/{name}`), `RemotePipeline` asks the model's security service to seal the `MapIdentity` result:
  - **External mode**: seals the mapped `UserId`, `TenantId`, `Roles`, and `AllowedCompanyIds` for the requested companies.
  - **Built-in mode**: parses `UserId` as `Guid`, verifies the active `SpoUser`, ignores mapped role names in favor of stored assignments,
    and intersects `AllowedCompanyIds` with `spo_user_company` (refusing unknown/inactive users with `SPO1207`).
    Since `0.1.0-alpha.7`, it also compares `SpoRemoteIdentity.SecurityStamp` with the user's current stamp in constant time. A missing or stale stamp is refused
    with `SPO1207`, so a token issued before a password change, a sign-out everywhere or a role change stops working at the next request.
    `MapIdentity` must copy the stamp from the token: when the host issues its token after sign-in, it writes the stamp of the sealed context (`context.SecurityStamp`) into the token, and `MapIdentity` copies it back into `SpoRemoteIdentity.SecurityStamp`; the status-only outcome read of
    a locked user does not check it, because an administrator lock rotates the stamp itself. In external mode the stamp is ignored.
- Starting a middle-tier host whose served model has `UseSecurity` without a registered security service fails closed at startup with
  `SpoMiddleTierException` (`SPO1370`).
- Remote clients can request a UI permission hint via `await factory.GetPermissionsAsync(companyIds, ct)` (`POST /v1/permissions`). See
  [Middle tier — Permission snapshot](middle-tier.md#permission-snapshot).

---

## See also

- [Security seams](security-seams.md) — lower-level Core seams (`ISpoQueryFilter`, `ISpoFieldAccess`, `ISpoWriteGate`).
- [Middle tier](middle-tier.md) — serving a secured model over HTTP and using `GetPermissionsAsync`.
- [Audit rows](audit-rows.md) — audit trail and `ISpoAuditAccess`.
- [Error handling](error-handling.md) — security error codes (`SPO1168`, `SPO1169`, `SPO1295`–`SPO1307`, `SPO1346`, `SPO1347`, `SPO1370`).
