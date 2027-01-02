# Middle tier

<!-- spo-feature: middle_tier -->
Available since `0.1.0-alpha.4.2`. Current pre-release: `0.1.0-alpha.11`.

The middle tier lets a .NET client use the same ObjectSpace API against a server instead of a database.
It is experimental; the API may still change. What works through it today: reads and commits, LINQ queries with paging and aggregates, saved
filters, [files](files.md), nested and non-persistent ObjectSpaces, [audit](audit.md) reasons, permission snapshots and named server actions, with
your own identities or with [built-in sign-in](sign-in.md). The [member reference](#member-reference) at the end lists every member of `ISpoObjectSpace` and of the
query surface; the repository's tests keep it complete.

**Try it.** The repository has a [middle-tier sample](https://github.com/skvorc-dev/FrelisSPO/tree/main/samples/MiddleTier): an ASP.NET Core server with its own JWT sign-in and a console client, with a README that says what runs on the server and what on the client.

## Shape of an application

- **Shared model assemblies.** The server and every client reference the business objects and register the same model modules. The sample uses one shared project, `SpoExample.Module`. Applications can register more than one `ISpoModule`.
- **The client uses a remote ObjectSpace.** It works with the same classes and the same API as against a local database: `CreateObject`, `Query`, `CommitChanges`. A client builds its model from the same modules and sends the model's fingerprint with every request. A mismatch is refused. Since `0.1.0-alpha.7` the fingerprint includes additional storage and wire details: update the client and server together.
- **There is no DTO layer.** The business objects are the contract; nothing maps them to a second set of types and back. A `Select` projection is only an optional read-only shape for speed.
- **Named server actions are the exception.** Use one only for what a remote ObjectSpace refuses (see the [member reference](#member-reference)) or what must run on the server; its arguments and result are the only extra types an application writes (`MarkPaidArgs` and `MarkPaidResult` in the sample).

## Set up the server

The server is an ASP.NET Core application. It registers the database, says which classes a client may use, and maps the routes under a base path:

```csharp
var builder = WebApplication.CreateBuilder(args);
// Your own authentication and authorization go here. With JWT bearer tokens set MapInboundClaims = false: otherwise ASP.NET Core
// renames the "sub" claim and MapIdentity below finds no user.

builder.Services.AddSpo(new SpoModelBuilder().AddModule<SampleModule>().UseMiddleTierRequestLog().Define(), o =>
{
    o.Database = "sqlite";
    o.ConnectionString = builder.Configuration["Spo:ConnectionString"];
    // Signs paging cursors. At least 32 random bytes, the same on every server instance; keep it with your other secrets.
    o.UseCursorKeys([Convert.FromBase64String(builder.Configuration["Spo:CursorKey"]!)]);
});
builder.Services.AddSpoMiddleTier(o => o
    .Expose<Product>(SpoRemoteAccess.Read)
    .Expose<SalesOrder>(SpoRemoteAccess.All)
    .MapIdentity(user => user.FindFirstValue("sub") is { } sub ? new SpoRemoteIdentity { UserId = sub } : null));

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapSpoMiddleTier("/spo");
app.Run();
```

- **A cursor key is required** outside the Development environment; without one the server refuses to start (`SPO1229`).
- **Nothing is reachable by default.** A class that is not exposed is refused, and so is a caller for whom `MapIdentity` returns null.
- **With built-in security** (since `0.1.0-alpha.7`), `MapIdentity` also returns the user's security stamp; see [the values the server sets](#values-the-server-sets).
- Serve it over HTTPS. A client refuses plain `http` unless `AllowInsecureHttp` is set, which is intended only for local testing. The option permits HTTP to any host, so leave it off in production.

## Set up the client

The client builds its model from the same module and gets a remote ObjectSpace from a scoped factory. In a console client, import `Frelis.SPO.Core.Model`, `Frelis.SPO.Core.Query`, `Frelis.SPO.MiddleTier.Client` and `Microsoft.Extensions.DependencyInjection`.

```csharp
var services = new ServiceCollection();
services.AddSpoMiddleTierClient(new SpoModelBuilder().AddModule<SampleModule>().Define(), o =>
{
    o.BaseAddress = new Uri("https://orders.example.com/spo/");
    o.AccessToken = (_, _) => ValueTask.FromResult<string?>(token);   // the bearer token of your own sign-in
});

await using var clientServices = services.BuildServiceProvider();
await using var scope = clientServices.CreateAsyncScope();
var factory = scope.ServiceProvider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
await using var space = await factory.CreateObjectSpaceAsync();
var order = await space.Query<SalesOrder>().Where(o => o.Status == "Open").FirstOrDefaultAsync();
if (order is not null)
{
    order.Status = "Paid";
    await space.CommitChangesAsync();
}
```

A query without a limit is refused when it finds more rows than the server's `MaxPageSize`; ask for one row or a page.
The factory carries the signed-in user's session, so resolve it from a service scope, never from the root provider.

`SpoMiddleTierClientOptions.Timeout` bounds the complete ordinary response, including the body and its final size check. Since `0.1.0-alpha.7`, the default HTTP handler also interrupts a waiting synchronous body read at the deadline. If you supply a handler, its synchronous response stream must unblock a pending read when disposed. For a custom `SocketsHttpHandler`, set `MaxResponseDrainSize = 0` so closing an incomplete response does not wait to drain it.

For a remote ObjectSpace or named server action, `CompanyIds` is copied into a read-only list when you initialize the
options. Order is preserved and the first company is current. Create new options to change the selection.

## Moving a local database to a server

The server's model calls `UseMiddleTierRequestLog()`, which adds the request log table `spo_requests` and its migration stream `spo.middletier`. A database that was migrated without it (for example the local database of a desktop application) does not have that stream, so a server that starts with `RequireCurrent` refuses it. Add the stream by running the migration step once with the server's model (`ISpoObjectSpaceFactory.MigrateAsync`, as in `samples/SpoExample.Migrate`, but with `UseMiddleTierRequestLog()` on the model builder); it creates `spo_requests` and records the stream, and the application's own streams are left as they are. The reverse is not refused the same way: a model without the request log, opened on a database that has the stream, reports the state `Newer` (the database is ahead of the application: it has a stream the model does not know), so a client or a local application with the old model does not open a server's database by accident. A remote client's model never needs the log.

## Substring search is opt-in

`Contains` and `EndsWith` (a `LIKE` with a leading wildcard, which no index serves) answer `SPO1220` on a middle-tier server unless the entity that declares the searched field is exposed with `SpoRemoteAccess.Search`, which `SpoRemoteAccess.All` does not include (`o.Expose<Customer>(SpoRemoteAccess.All | SpoRemoteAccess.Search)`). The flag is checked on the declaring entity also when the field is reached through a reference or an `Any` condition. A term shorter than `MinSearchTermLength` (3 by default) is refused too, a filter may hold at most `MaxSearchClauses` (4 by default) such matches, values are always parameters with the wildcards of the term escaped, and `MaxPageSize` bounds the answer. `StartsWith` needs no flag.

## Ping and availability

The server maps one more route under the base path: an anonymous `GET {base}/v1/ping`. It is the only route that is not a `POST`, and the
only one without authentication.

| Answer | Meaning |
|--------|---------|
| `200` | The server is up and its database answers. |
| `503` | The server is up and its database does not answer. |

Both answers have an **empty body**, and the only header is `Cache-Control: no-store`: no version, no names, no error text. The route runs
before the request authenticator, the identity mapping and the model-fingerprint check, so a caller with an expired or invalid token gets the
same plain answer as one without a token, and an application's `RequireAuthorization` on the returned group does not apply to it. Pings cannot
load the database: the server answers from one database check at most 5 seconds old, and only one check is ever in flight. A server on SQLite
(a local file) always answers `200`.

The client factory uses it for the same two calls as a local data layer ([availability](availability.md)):

```csharp
SpoAvailabilityResult result = await factory.CheckAvailabilityAsync(cancellationToken: ct);   // GET, no token, no body
var monitor = factory.Availability();
monitor.Changed += (_, e) => { /* e.State, e.Attempt of e.Tries, e.NextTry, e.ErrorCode */ };
monitor.Start();           // a client app starts while the server is down, and the monitor reports it
```

| What the client sees | Result |
|----------------------|--------|
| `200` | Available. |
| `503` | Not available, `SPO1352`: the server is up, its database is down. |
| No answer, connection refused, timeout, a redirect or any other status (a gateway page) | Not available, `SPO1244`. |

The retries are those of the local monitor (attempt 1 of 3 at once, then after 10, 20 and 30 seconds, then `Unavailable`, back to `Available`
at the first success). Configure the members of the existing `SpoMiddleTierClientOptions.Availability` instance, such as
`o.Availability.CheckInterval = TimeSpan.FromSeconds(60)` in the client registration callback. The monitor belongs to the client
and is shared by every scope.
Real calls feed it once it is started: a call that cannot reach the server starts the retries at once (the failure is `SPO1244`), and a
successful call ends them. Cancelling a check throws `OperationCanceledException`. Results and events hold the error code only, never the
address.

## Permission snapshot

A remote client's user interface can ask the server what the signed-in user may do in a company before offering a command:

```csharp
var perms = await factory.GetPermissionsAsync([companyId], ct);
var invoicePerms = perms.For<Invoice>();
bool canCreate = invoicePerms is not null && invoicePerms.Create != SpoPermissionGrant.Denied;
bool canDelete = invoicePerms is not null && invoicePerms.Delete != SpoPermissionGrant.Denied;
bool canPost   = perms.HasOperation("invoices.post");
bool showCost  = invoicePerms?.CanReadField(nameof(Invoice.UnitCost)) ?? false;
```

The client calls `POST {base}/v1/permissions` with the same headers, model fingerprint and company selection as every other route. The server
answers from the same compiled permission set as every request:

- **Per exposed class**: `Read`, `Create`, `Update`, `Delete` and `Search` (`SpoPermissionGrant.Denied`, `SomeRows`, or `AllRows`), intersected with the server's allowlist.
- **Protected fields**: fields of exposed classes whose read or write is denied (`CanReadField` / `CanWriteField`).
- **Named operations**: the named operations the caller holds in the current company (`HasOperation`).
- **Nothing else**: unexposed classes, other users' data, role names and rule criteria never appear in the answer. With security enabled on the served model, the route refuses any context not sealed by the security service (`SPO1295`).

`For<T>()` returns null for an unexposed class. Treat a missing entry as denied. **Hint only, never a security boundary.** A criteria rule answers `SpoPermissionGrant.SomeRows` because the client cannot evaluate server-side
criteria. The server still enforces every rule, row and field on every read, commit and server action regardless of what the UI displays.

**Caching and refresh.** The scoped factory caches the snapshot per token and company selection. Every middle-tier response carries the
tenant's `Spo-Security-Version` header when security is active; whenever any call returns a newer version, or when the caller switches company
or token (or receives `401`/`403`), the client drops the cached snapshot so the next `GetPermissionsAsync` fetches a fresh one. Since `0.1.0-alpha.7`, a status-only commit receipt also drops the permission snapshot and session items.

## Application items on the context

Since `0.1.0-alpha.5`, experimental.

A hook that reads an application item, for example the user's permissions in `OnSaving`, finds it remotely only when the server adds it.
`UseContextItems` runs on the server for every request and builds the items from the signed-in user:

```csharp
builder.Services.AddSpoMiddleTier(o =>
{
    // MapIdentity, Expose ...
    o.UseContextItems(async (request, cancellationToken) =>
    {
        var store = request.Services.GetRequiredService<PermissionStore>();   // your own service
        HashSet<string> permissions = await store.ForUserAsync(request.Identity.UserId!, request.CompanyIds, cancellationToken);
        request.SetSharedItem("app.permissions", permissions);               // server and client
        request.SetItem("app.limits", new OrderLimits(request.Identity.UserId!));   // server only
    });
});
```

The same hook then runs on both sides:

```csharp
protected override void OnSaving(SpoSavingContext save)
{
    if (!save.ExecutionContext.TryGetItem<IReadOnlySet<string>>("app.permissions", out var granted) || !granted!.Contains("orders.write"))
        save.Reject("APP01", "You may not change orders.");
}
```

- **The server is the authority.** Nothing in a request carries an item. The client's copy is advisory: its hooks refuse early, and the server
  runs its hooks again with its own items. A client that changes its copy changes nothing on the server.
- **Server only unless shared.** `SetItem` takes a value of any type and keeps it on the server; the client never sees it, so a hook that also
  runs on the client must not require it. `SetSharedItem` also sends the value to the client, so share only what the user may see.
- **Shared types are a closed set:** `bool`, `int`, `long`, `decimal`, `string`, `Guid`, `DateTimeOffset`, `DateOnly`, and a `HashSet`,
  `FrozenSet` or `ImmutableHashSet` of `string`, `Guid` or `int` with the default (for strings: ordinal) comparer, without a null. A shared set
  is read-only on both sides: read it as `IReadOnlySet<T>`, whatever type you set. Anything else is `SPO1245`; turn an enum, a list or your own
  class into one of these first.
- **Keys** have 1 to 128 characters and never start with `spo.` (`SPO1245`).
- **Limits:** at most 64 shared items and `MaxSharedItemBytes` bytes of them (64 KiB by default), else `SPO1246`. Server-only items are not
  counted. A refused item fails the request. The client gets the error code. The server log records the code, exception type and stack trace.
- **When it runs:** after every check of the request (user, model, identity, companies, request authenticator, body, limits, allowlist), under
  the request's timeout, before the operation. It does not run for the ping, nor for the question about a lost commit without a company in company
  mode. A failure fails the request (`SPO1225`). It runs on every request, so cache what it reads.
- **`request.Services` is a scope of its own.** An `ISpoObjectSpace` resolved there runs as the caller, without items; read with it, do not write.
  Never resolve the scoped `ISpoObjectSpace` from the HTTP request's own services before the operation (an authentication handler, a policy, the
  request authenticator): such a request fails (`SPO1225`). Create an ObjectSpace of your own there.
- **Refresh:** the client gets the shared items with the `session` answer, which it reuses per token and companies for
  `SessionCacheDuration` (2 minutes) and drops on a `401` or `403`. An ObjectSpace keeps its context for its whole life, so a change shows in an
  ObjectSpace created after that; the server uses the new items at once. A request answered from the request log (a repeated commit or action) is
  not checked again.
- **Items count in your rules.** A query filter that reads an item (`SpoFilterContext.Item`) and a write gate see them on the server, so this
  function is part of your trusted code.
- **With `UseSecurity`**, items are added to the sealed context. `WithCompany` and `WithActiveCompanies` return a context without them.
  A local host supplies its own [application items at issuance](security.md#local-application-items).
- **Same version:** a client older than the server refuses a session answer that has items (`SPO1200`).

## Audit reason and correlation id

> **Known issue in `0.1.0-alpha.6`:** `Reads`-level auditing missed remote read answers, and get-by-key on an audited model could throw `SPO1217` after the answer. Fixed in `0.1.0-alpha.7`.

Since `0.1.0-alpha.7` the server records the read answers it sends under the caller’s context, including association loads, includes and the public refresh (also used for get-by-keys). The selected server audit level and failure mode decide whether an entry is written and whether an audit storage failure blocks the read. See [Level `Reads`](audit.md#level-reads).

A client sets `space.AuditReason` and `space.AuditCorrelationId` like a local application ([audit](audit.md)); they travel with the commit and, as locally, are cleared when it succeeds and kept when it fails.
The server checks length and characters again (`SPO1393`, before anything is read or written) and uses the two values as audit text and for
nothing else: no rule, filter or permission reads them. Treat them as what the user typed, not as a fact the server established. A server hook
may set other values during the commit (`save.Space.AuditReason`), which then are written. A server older than the client refuses a commit that
carries one (`SPO1200`); a commit without them is unchanged on the wire. No application item carries them: the `spo.` item keys stay reserved.

## What a remote client cannot do

A remote ObjectSpace does its work on the server, so a few things work differently from an ObjectSpace on a database and some are not there
at all. Each refusal below is a typed error before anything is sent or written, never a silent change. The rules in full are in the
[remote access design](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/architecture/remote-access.md).

**Security tables are never exposed.** `MapSpoMiddleTier` refuses a class whose hierarchy root is marked security relevant (`SPO1490`), a class derived from one included; the message names the class.

### Members it refuses

These throw `SPO1216` naming the member, before anything is sent. Do such work on the server instead: in a **named server action**
(`MapAction` on the server, `RunServerActionAsync` on the client), which runs in one transaction under the caller's context, or in a local
ObjectSpace of the server.

- **Transactions and row locks:** `ExecuteInTransaction` and `GetForUpdate`. A transaction or a lock never spans requests: each commit is one
  server transaction, and reads, locks and writes that belong together run in a server action.
- **Bulk statements and SQL:** `ExecuteUpdate`, `ExecuteDelete`, `SqlQuery`, `ExecuteSql` and `ToSqlString`. No SQL text crosses the wire.
- **Server rules a client may not bypass:** `Purge`, `IgnoreFilter` and `WithoutHooks`.
- **Number administration:** `SetNextNumber`, `CheckNumbers` and `AcceptSuppliedNumbers`.
- **Unsupported query shapes:** `Join`, `GroupJoin`, `GroupBy`, `SelectMany` and `Distinct`. A `Select` of member paths, supported computed values and whole complex value types works, as do `Count`, `Any` and the supported aggregates; a grouped result needs a server action.
- **A filter that reads a context value:** the server fills those values from the caller's identity, so a client never sends one.
- **Copying a file:** `CopyAsync`. Taking content in, reading it with `OpenReadAsync` and verifying it with `VerifyAsync` work ([files](files.md)).
- **Personal data administration:** subject export, erasure, restriction, retention and key administration use a local ObjectSpace on the server.
- **The totals form of `ToPage`:** `ToPage` without totals works; ask `Count` or an aggregate separately.
- **On the client factory:** `CreateSystemObjectSpace`, a named data layer, and a context of your own in `SpoObjectSpaceOptions.Context`.

Not sent yet, and refused the same way:

- the streaming `AsEnumerable` and `AsAsyncEnumerable`, and chunked streaming (`SPO1216`): use `ToList`, or page with `ToPageAfter`;
- `CreateServerCollection` (`SPO1216`): page with `ToPage` or `ToPageAfter`;
- a sort with a comparer, the culture collation of a local query (`SPO1216`): sort without one, and the column's own collation applies on the
  server;
- `OfType` and an `is` type test on an inheritance hierarchy (`SPO1013` naming `OfType` or `TypeIs`): query the derived class itself (`Query<Refund>()`), which works.

### Limits of a query

- Built-in scalar functions on stored fields work in filters, sorts and projections over the wire, and supported arithmetic in filters and projections. The server validates the field and the function, then computes the result in SQL. A query can also be sorted by a registered function or a child total (`Sum`, `Min`, `Max`); such computed sorts support offset paging. A sort by arithmetic (`OrderBy(x => x.Price * x.Count)`) is `SPO1013` on the client: sort by a stored field, or sort the loaded rows. [Built-in scalar functions](querying.md#built-in-scalar-functions)
- **Substring search** is opt-in per entity (`SPO1220`), as described above.
- **One row budget per answer:** an answer holds at most `MaxPageSize` rows (1000 by default), the rows of its loads and includes counted with
  the query's own. Past it the request fails with `SPO1210`, never with a shorter list; a `Take` above `MaxPageSize + 1` is `SPO1210` too, where a
  local query reads any page. Read more rows page by page with `ToPageAfter`.
- **Cursors** of `ToPageAfter` are signed by the server, expire after `CursorLifetime` (24 hours by default, `SPO1283`) and belong to the user
  and the query that got them (`SPO1284`).
- **A synchronous call on a browser, Android or iOS** is `SPO1091`: those clients are async-only.

### Values the server sets

- A client never sets a value the server owns: a database-generated key, a sequential number and its frozen series fields, audit times and "by" columns,
  the version, the soft-delete flag, tenant and company. The server sets them during the commit and they are in your objects when
  `CommitChanges` returns; a value your code put there is refused (`SPO1218`).
- With `KeepSuppliedAuditTimes`, an audit time or "by" value your code set is refused on the client (`SPO1218`) instead of being kept. An import
  that keeps its audit values runs on the server.
- The text "by" columns hold the authenticated caller's user ID. In built-in security mode the model also stores the user's Guid in its actor ID columns. Locally the actor can be absent.
- A field the caller may not write is refused whenever a change carries it, whatever its value, as `SpoAccessDeniedException`
  (`spo.field-not-granted`), as a local commit does. The write gate runs after the server's setters, `OnSaving` passes and `OnSavingServer`.
  The setters and saving passes run before the write transaction, and `OnSavingServer` and the gate run inside it. A denial rolls back the
  transaction, and no pending row edits or new rows from those hooks are saved. A field the server sets stays `SPO1218`.
- A reference to a row of another class of a hierarchy is `SPO1191` only for a caller who may read that class; for any other the reference
  loads empty, as for a key no row holds, so the error never tells that a row exists.
- When a remote commit fails, server-generated values from that failed transaction do not reach your objects. Your pending edits, including edits from client hooks, remain available.

### Hooks and the execution context

- **A hook without a side runs twice:** on the client before the request, and again on the server's copy of the object. A hook with an effect
  outside its object (a log line, a counter, a message) should be a `Server` hook.
- **Server hooks get the server's copy.** What a `Server` hook, or the server's run of a hook without a side, changes on the client's objects or
  reads from client-side state is not part of the commit. What it changes on its own object comes back with the commit's answer.
- **Every server commit is async:** a server hook's async form runs for a synchronous `CommitChanges` too, so an async-only server hook does not
  refuse a synchronous commit (`SPO1082` locally).
- **A failure inside a server hook** (an exception, a `Cancel()` of the server's ObjectSpace, a call the commit refuses) is `SPO1225`: the commit
  rolls back and your objects keep their changes. A hook's rejection arrives as `SpoCommitRejectedException` (`SPO1081`) with the code
  `spo.not-reported`, no text and without the rejected object, since the server sends neither. Of the security package's rejection codes,
  `SPO1304` to `SPO1309` travel (never their text) and are the rejection's code, as locally; `SPO1301`, `SPO1302`, `SPO1303` and `SPO1310`
  do not, because they tell about stored roles.
- **A rejected change of security data** (for example in a server action that commits a user): a security class is never exposed, so there is
  no object to reject. The client throws `SpoMiddleTierClientException` whose `Code` is the first rejection's code when it is `SPO1304` to
  `SPO1309`, and `SPO1081` otherwise.
- **The context comes from the server.** `Context` is built from the caller's identity: user, roles, the tenant in tenant mode and the companies
  in company mode. Your own context instance and its items do not travel, and the context always has a user. Items your hooks need are added on
  the server: see [Application items on the context](#application-items-on-the-context).
- **In built-in security mode the identity carries the security stamp (since `0.1.0-alpha.7`).** `SpoRemoteIdentity.SecurityStamp` is required and must equal the
  user's current stamp, as sign-in returned it; the host writes the stamp of the sealed context into its token when it issues it after sign-in, and `MapIdentity` copies it back from the token. A missing stamp, or one from before a stamp rotation
  (password change, sign-out everywhere, a role change), is refused with `SPO1207`. The one exception is the status-only outcome read of a locked user, which does not check the stamp (a lock
  rotates it). External mode ignores it. In alpha.6 the middle tier validates the stored user and assignments but does not check the stamp supplied with the identity. See [Security](security.md#middle-tier).
- **The server builds a new ObjectSpace for each request**, so query filters and field access are asked again on every request, not once per
  client ObjectSpace.

### Writes and errors

- **The write filter is checked against the row as stored:** an update or delete of a row the filter hides is `SPO1168` and nothing is
  written, also when the row was hidden after you loaded it without its version moving (locally that is the concurrency error or "row
  missing").
- **A constraint violation** names the table, the columns and the model's index or foreign key from the client's own model; a constraint name
  only the database knows does not travel, so `Constraint` is null then.
- **A delete blocked by referrers** (`SPO1110`) names only referring classes the server exposes, with keys only for classes the caller may read;
  the count of hidden referrers is not sent (`HiddenCount` is 0).
- **A key held by a soft-deleted row** is `SPO1071` only for a caller who may read that row; any other caller gets the plain unique violation
  (`SPO1028`).
- **A sign-in that expires during a request** is `SPO1311` with HTTP 401 (`SpoMiddleTierClientException`): ask the user to sign in again.
- **An error the server has no code for** is `SPO1225`, with a log entry on the server and no SQL, values or stack trace in the answer. The log
  entry has the types of the exception and its inner exceptions, the Frelis SPO code if there is one, and the stack traces, never a message: a
  database's message may quote a value (see [Error handling](error-handling.md)). To record the message of an exception your own action or hook
  throws, log it there.
- A new row with a database-generated key keeps `Id` at zero on the client until the server confirms the insert. References
  and links to other generated rows in the same commit use change-set positions until those rows have keys. A readable result
  assigns the key to the original client object. A saved row the caller cannot read is detached and sends no key.
- **A commit whose answer was lost** is settled by asking the server for its outcome: a commit the database made returns its result instead of
  `SpoCommitUncertainException`, which is thrown only when the server cannot settle it either. That result is the one a normal commit gets: an
  object the server found unchanged stays in the ObjectSpace, and rows server hooks created arrive. A commit that wrote nothing is reported
  not done (`SPO1223`); nothing was written.
- **More statements, never fewer rules:** the server reads every row of a change set by key under the caller's filters before it applies the
  values, and a load by owner keys reads the owners first, so a remote call runs more statements than the same local call. Statement and plan
  caches live on the server; the client has none.

## Client platforms

`Frelis.SPO.MiddleTier.Client` has no ASP.NET Core and no reflection on its default path; Core and the client are trim and AOT
analyzer clean. The repository proves it on each target with the same round trip (create and commit an object whose number the
server sets, read it back, ask `outcome`), in `samples/MiddleTier.Platforms` and the scripts in `scripts/platforms`:

| Platform | What proves it | How |
|---|---|---|
| Desktop, trimmed | `dotnet publish` with trimming: 0 trim warnings, the binary runs the round trip | `scripts/platforms/publish-check.sh` |
| Desktop, native AOT | `dotnet publish` with `PublishAot` (linux-x64): 0 AOT warnings, the binary runs the round trip | `scripts/platforms/publish-check.sh` |
| Blazor WebAssembly | a published Blazor WebAssembly app runs the round trip in headless Chrome | `scripts/platforms/wasm-roundtrip.sh` (needs the `wasm-tools` workload and Chrome) |
| Android | the same client builds for `net10.0-android`; a run on a phone is a manual step | `scripts/platforms/android-build.sh` |
| Blazor Server | an ordinary server-side .NET client: register `AddSpoMiddleTierClient` and use the async API | see below |

Rules that hold on every platform:

- A browser and a phone use the async API only: a sync call throws `SPO1091` before anything is sent (Android and iOS too).
- The client sets no socket properties in a browser, where the handler is the browser's `fetch`. A redirect is refused by `fetch` itself
  (`redirect: "error"`), so a token never follows one; the call then fails like a lost answer (`SPO1244`), not as `SPO1242`.
- A browser calls a server on another origin only if the server allows it with CORS (the sample serves the page and the middle
  tier from one origin, so it needs none). The route needs the headers `Authorization`, `Content-Type`, `Spo-Model`, `Spo-Request`
  and `Spo-Companies`.
- Plain HTTP is for a local test server only (`AllowInsecureHttp`); a phone also needs the network security setting for cleartext
  traffic, which the sample enables and a real app does not.

**Blazor Server** needs no extra project. The component code runs on the server in the app's own process, so it is the same
.NET client as on the desktop: register it once with `AddSpoMiddleTierClient(model, o => ...)`, give `AccessToken` the signed-in
user's token (for example from the circuit's authentication state), and use the async API. Create the ObjectSpace per
operation or per component scope, never one shared between circuits: an ObjectSpace is not thread-safe, as everywhere else.

## Member reference

Every member of `ISpoObjectSpace` and of the query surface, and what a remote client does with it.

`local` works in the client as it does against a database, `read` and `commit` go to the server, and `refused` throws `SPO1216` on a remote client before anything is sent. A named server action does such work on the server.

<!-- member-table:start -->

| Member | What a remote client does | Note |
|---|---|---|
| `Context` | local |  |
| `CancellationToken` | local |  |
| `Cancel` | local |  |
| `CreateObject` | local |  |
| `Clone` | local | Copies the object graph into the client ObjectSpace. Reads use the existing read operations and persistence uses the normal commit. Stored file and image content is read and uploaded as an independent copy. Attachment collections require explicit copying. |
| `CloneAsync` | local | The asynchronous form uses the same reads and commit behavior. |
| `CreateNestedObjectSpace` | local | A child lives on the client only: it copies the parent's objects and reads through the parent's seam; its commit merges into the parent and sends nothing, and only the root commits to the server. |
| `Parent` | local |  |
| `IsNested` | local |  |
| `IsNonPersistent` | local |  |
| `CreateNonPersistentObjectSpace` | local | A non-persistent ObjectSpace lives on the client only: it reads through its link's seam like a child, its commit accepts the changes in memory and sends nothing. |
| `Delete` | local |  |
| `Restore` | local |  |
| `Rollback` | local |  |
| `Files` | refused | File maintenance runs where the files and the database are: on the server. Reading, uploading and verifying file content work remotely ([files](files.md)). |
| `Discard` | local |  |
| `ModifiedObjects` | local |  |
| `IsModified` | local |  |
| `IsModifiedObject` | local |  |
| `IsNewObject` | local |  |
| `IsObjectToDelete` | local |  |
| `GetPendingIntent` | local |  |
| `GetOriginalValue` | local |  |
| `IsGranted` | local |  |
| `IsDelayedLoaded` | local | always true on a client in this build: a delayed value is not carried yet, see `LoadDelayed` |
| `IsErased` | local | always false on a client in this build: the server sends an erased value as empty, and the flag does not travel yet |
| `PersonalData` | local | the accessor exists, but export, erasure, restriction, retention and key administration are refused remotely; run them on the server |
| `GetTenantOf` | local |  |
| `GetCompanyOf` | local | after a commit the company of a saved insert is kept; a saved row's company is read once |
| `GetCompanyOfAsync` | local | reads the company asynchronously when the company is not already known |
| `SetCompanyOf` | local |  |
| `Query` | local | builds the queryable; its terminals are `read` |
| `Dispose` | local |  |
| `DisposeAsync` | local |  |
| `IsDisposed` | local | Reports the lifetime of the client ObjectSpace. |
| `SetReference` | local | by key |
| `Committing` | local |  |
| `ObjectSaving` | local |  |
| `ObjectDeleting` | local |  |
| `ObjectSaved` | local |  |
| `ObjectDeleted` | local |  |
| `BulkExecuted` | local |  |
| `Committed` | local |  |
| `CommitFailed` | local |  |
| `CommitCancelled` | local |  |
| `ObjectChanged` | local |  |
| `ObjectsChanged` | local |  |
| `ObjectLoaded` | local |  |
| `ModifiedChanged` | local |  |
| `RollingBack` | local |  |
| `RolledBack` | local |  |
| `ObjectReloaded` | local |  |
| `Refreshing` | local |  |
| `Refreshed` | local |  |
| `NestedCommitting` | local |  |
| `NestedCommitted` | local |  |
| `ReloadObject` | read |  |
| `ReloadObjectAsync` | read |  |
| `Refresh` | read |  |
| `RefreshAsync` | read |  |
| `GetObjectByKey` | read |  |
| `GetObjectByKeyAsync` | read |  |
| `GetObjectHandle` | local | Formats the class and stored identity on the client. |
| `GetObjectHandleAsync` | local | Formats the handle with cancellation. |
| `GetObjectByHandle` | read | Resolves the handle through the scoped keyed read. |
| `GetObjectByHandleAsync` | read | Resolves the handle through the scoped keyed read. |
| `GetObjectsByKey` | read |  |
| `GetObjectsByKeyAsync` | read |  |
| `GetObject` | read |  |
| `GetObjectAsync` | read |  |
| `FindObject` | read |  |
| `FindObjectAsync` | read |  |
| `Evaluate` | read | Runs one scoped query aggregate over a filter. |
| `EvaluateAsync` | read | Runs one scoped query aggregate over a filter. |
| `Load` | read |  |
| `LoadAsync` | read |  |
| `Where` | read |  |
| `Select` | read | member paths, supported computed values and whole complex value types |
| `OrderBy` | read |  |
| `OrderByDescending` | read |  |
| `ThenBy` | read |  |
| `ThenByDescending` | read |  |
| `Skip` | read |  |
| `Take` | read |  |
| `Include` | read |  |
| `ThenInclude` | read |  |
| `IncludeDeleted` | read |  |
| `OnlyDeleted` | read |  |
| `ReadOnly` | read |  |
| `ToList` | read |  |
| `ToListAsync` | read |  |
| `First` | read |  |
| `FirstAsync` | read |  |
| `FirstOrDefault` | read |  |
| `FirstOrDefaultAsync` | read |  |
| `Single` | read |  |
| `SingleAsync` | read |  |
| `SingleOrDefault` | read |  |
| `SingleOrDefaultAsync` | read |  |
| `Count` | read |  |
| `CountAsync` | read |  |
| `LongCount` | read |  |
| `LongCountAsync` | read |  |
| `Any` | read |  |
| `AnyAsync` | read |  |
| `Sum` | read |  |
| `SumAsync` | read |  |
| `Min` | read |  |
| `MinAsync` | read |  |
| `Max` | read |  |
| `MaxAsync` | read |  |
| `Average` | read |  |
| `AverageAsync` | read |  |
| `ToPage` | read | the totals form is refused (`SPO1216`) |
| `ToPageAsync` | read | the totals form is refused (`SPO1216`) |
| `ToPageAfter` | read |  |
| `ToPageAfterAsync` | read |  |
| `ToLookupList` | read |  |
| `ToLookupListAsync` | read |  |
| `CommitChanges` | commit |  |
| `CommitChangesAsync` | commit |  |
| `Purge` | refused |  |
| `AuditReason` | local | sent with the commit; the server checks it again |
| `AuditCorrelationId` | local | sent with the commit; the server checks it again |
| `Audit` | refused | the audit trail is read, sealed, verified and purged on the server; a remote client is refused before any call |
| `LoadDelayed` | refused | a delayed property (`[SpoDelayed]`) is not carried by the middle tier yet; the server withholds its value, so the client reads it as not granted (`SPO1169`) |
| `LoadDelayedAsync` | refused |  |
| `GetForUpdate` | refused |  |
| `GetForUpdateAsync` | refused |  |
| `SetNextNumber` | refused |  |
| `SetNextNumberAsync` | refused |  |
| `AcceptSuppliedNumbers` | refused |  |
| `CheckNumbers` | refused |  |
| `CheckNumbersAsync` | refused |  |
| `SqlQuery` | refused |  |
| `ExecuteSql` | refused |  |
| `ExecuteSqlAsync` | refused |  |
| `ExecuteInTransaction` | refused |  |
| `ExecuteInTransactionAsync` | refused |  |
| `ExecuteDelete` | refused |  |
| `ExecuteDeleteAsync` | refused |  |
| `ExecuteUpdate` | refused |  |
| `ExecuteUpdateAsync` | refused |  |
| `WithoutHooks` | refused |  |
| `IgnoreFilter` | refused |  |
| `Join` | refused |  |
| `GroupJoin` | refused |  |
| `GroupBy` | refused |  |
| `SelectMany` | refused |  |
| `Distinct` | refused |  |
| `AsEnumerable` | refused |  |
| `AsAsyncEnumerable` | refused |  |
| `ToSqlString` | refused |  |
| `CreateServerCollection` | refused |  |
| `All` | read |  |
| `AllAsync` | read |  |
| `Contains` | read |  |
| `ContainsAsync` | read |  |
| `Last` | read |  |
| `LastAsync` | read |  |
| `LastOrDefault` | read |  |
| `LastOrDefaultAsync` | read |  |
| `ElementAt` | read |  |
| `ElementAtAsync` | read |  |
| `ElementAtOrDefault` | read |  |
| `ElementAtOrDefaultAsync` | read |  |
| `ToArrayAsync` | read |  |
| `ToDictionaryAsync` | read |  |

<!-- member-table:end -->
