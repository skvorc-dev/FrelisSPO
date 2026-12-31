# Remote access: middle tier and Web API (draft)

**Status: specified, not implemented.** This holds for the Web API part (OData, GraphQL), which follows after `10.0.0-preview.1`
. The middle tier described here is built in this repository and experimental since `0.1.0-alpha.4.2`
(`Frelis.SPO.MiddleTier`, `Frelis.SPO.MiddleTier.Client`); its guide and limits are in
[site/middle-tier.md](../../site/middle-tier.md). Planned means unavailable.

## Goal

Two ways to reach a Frelis SPO model over the network, both on the same server pipeline:

| Package | For | Client sees |
|---|---|---|
| `Frelis.SPO.MiddleTier` + `Frelis.SPO.MiddleTier.Client` | .NET clients (desktop, mobile, Blazor WebAssembly) that want the ObjectSpace API without a database connection | an `ISpoObjectSpace` whose work runs on the server |
| `Frelis.SPO.WebApi` (`UseWebApi()`) | any HTTP client | OData v4 endpoints per exposed entity |
| `Frelis.SPO.GraphQL` (`UseGraphQL()`) | GraphQL clients | a spec-compliant GraphQL schema per model |

Each is opt-in: an application references only what it uses.

## One server pipeline, fail closed

Every request, whatever its protocol, runs the same way:

1. **Every endpoint requires an authenticated user.** The host authenticates (the built-in login, which is planned, or its own); issuing
   tokens is the host's job. A server without an authentication scheme refuses to start, unless a switch that only works
   in the Development environment is set.
2. The request gets a sealed execution context (user, roles, tenant, company; an external identity is supported). **Tenant
   and company come from the validated identity, never from a client field.**
3. **Entities are exposed by an explicit allowlist.** Never reachable remotely: the security and credential tables of
   users and roles, other system tables, the system ObjectSpace, all-tenant reads, bypassing a named filter, and raw SQL.
4. A server-side ObjectSpace does the work under the model's security seams: query filters, write gate, field
   access. The rules live on the server only; a client never sends a rule, a SQL text or a table name.
5. **Hooks:** `Server` and `Both` hooks always run on the server. A `Client` hook runs on the client and is convenience
   only: any hand-written HTTP client can skip it, so it never enforces anything.
6. **Limits** are server options with safe defaults; exceeding one is a typed error: filter depth and node count, `In`
   list size (within each provider's parameter limit), filter literal length, `Any` nesting (two deep), leading-wildcard
   `Like`, rows per answer, include depth, change-set entries and fields per entry, request body size, request timeout.
   Work is cancelled when the client disconnects.
7. **Errors** travel as a stable `SPO` code plus safe fields, never SQL, values or stack traces. A row the caller may
   not see answers exactly like a missing one. Every exception ends as an envelope: one the server has no code for is
   `SPO1225` (500) and a log entry on the server, nothing else. A path under the base answers 401 to a caller without a
   user, unknown paths included. CORS is closed by default; cookie authentication requires CSRF
   protection.

## The middle-tier protocol

A small protocol of our own over HTTP, JSON with source-generated `System.Text.Json` (works under trimming, AOT and in
WebAssembly). It carries ObjectSpace operations, not data-layer statements. The protocol version is in the route, and
the client sends the model fingerprint; a mismatch is a typed error before any operation runs. Authenticated requests
for an unsupported numeric protocol version receive HTTP 404 and `SPO1208`. Clients that understand the reason
include the requested and supported version labels in the error. A request to an unknown operation on a supported
version receives `SPO1208` without version details. The model fingerprint must match exactly (`SPO1209`).

Compatibility rules for `v1`:

- Built-in JSON messages reject unknown members. Adding an optional field still requires support from the receiving
  side before it can be sent. A field that changes identity, scope, authorization, or write constraints must be
  understood and enforced. Use a new protocol version if it cannot be introduced without changing `v1` semantics.
- A new operation can have its own route on `v1` when existing operations retain their behavior. A server without
  the operation returns `SPO1208`. A client can use the new operation when the server supports it.
- A new error code can describe a new refusal. Older clients receive it as a generic typed middle-tier error with the
  original code. Preserve the meaning and envelope of existing codes.
- Changes to existing wire shapes or meanings that older endpoints cannot safely read or reject require a version
  change. Endpoints that support multiple versions keep each version's routes and behavior distinct.

| Operation | Request | Response |
|---|---|---|
| Get by key | entity id, key | row values, version |
| Query | entity id, filter tree, sort, paging, includes (depth-capped) | rows (the shapes the local ObjectSpace loads) |
| Count, aggregates, projections | entity id, filter tree, shape | values |
| Keyed and batched loads | entity id, key list; or parent keys and a collection | rows, for references and collections (lazy and explicit loading) |
| Refresh | entity id, key list | current rows, or "gone" |
| Commit | request id, change set | commit result, or typed errors |
| Server action | request id, action name, typed arguments | the action's result |

- **Filters travel as the serialized form of `SpoFilter`**, the same criteria model the server already
  renders, without its context-value nodes. Constants are typed by the server from the member they compare with. The
  server checks every node against the model and the caller's field access; an unknown node or member is an error, not
  ignored. A LINQ shape the client cannot encode is a typed error on the client, the same as locally: no client-side
  evaluation.
- **The change set carries key, version and new values only.** The server loads each row under the caller's filters,
  applies the values, then runs server hooks, the write gate and field access, as a local commit does. A client value for
  a server-set field (key of a generated id, sequential number and its frozen series fields, audit times and "by"
  columns, version, soft-delete flag, tenant and company, database-filled columns) is refused, never ignored.
- **Commits are idempotent.** Every commit and server action carries a client-made UUIDv7 request id. The server stores
  the id with the result in the commit's own transaction; a repeat returns the stored result, and the client can ask for
  the outcome of an id whose answer it lost. This is how a dropped response or a cancellation that arrives after the
  database `COMMIT` is resolved, where a local commit would report "commit uncertain" (`SPO1014`). `outcome` of a
  committed id answers per entry, as a repeat of the commit does: an entry the server left unchanged
  stays unchanged and the rows server hooks created arrive, and the client checks that answer as a commit answer
  (`SPO1200` before any object is touched). The factory's outcome call, without a company, gets the status alone. A
  commit that writes nothing leaves no marker, so a lost answer to it is voided and reported not done (`SPO1223`);
  nothing was written, and the next `CommitChanges` sends any pending change again under a new request id.
- **The commit result** is the same as the local one: the values Frelis SPO set during the commit (generated keys, sequential
  numbers, versions, audit times and "by" columns), filtered by the caller's row and field read access, plus the rows
  that server hooks created. The client applies them to its tracked objects in place: **an invoice number assigned on
  the server is in the client's object when `CommitChanges` returns, with no reload.** A committed object whose entry was
  filtered out counts as accepted and then leaves the client's ObjectSpace. Values the database fills itself (defaults,
  triggers) come back once database-filled columns are read. A failure in an after-commit hook (`SPO1087`) still returns the result.
- **Transactions and locks do not span requests.** A commit is one server transaction. Reads, locks and writes that
  belong together run as a **named server action**: registered on the server by name with a source-generated typed
  argument record, run in `ExecuteInTransaction` under the caller's context, denied unless the caller is granted the
  operation of that name. There is no stand-alone remote lock.
- **Lazy loading:** on a desktop host the sync form uses a synchronous HTTP send, as a local lazy load reads the
  database; in a browser or on a mobile platform, where a sync call is refused (`SPO1091`), the client uses explicit
  and batched loading.
- **Sync and async** forms both exist on the client and are real, with cancellation as in the local ObjectSpace.
- **Errors keep their types:** concurrency conflicts, rejections from hooks, lock timeouts and deadlocks,
  security denials, value errors (`SpoValueException` with its code, named by entity id and field number on the wire and by the
  client's own table and column names in the exception), the model errors SPO1164, SPO1170 and SPO1188, and an integer
  overflow of a count or sum (`OverflowException`) arrive as the same exception types the local ObjectSpace throws.
- **The .NET client** takes a token callback or an `HttpMessageHandler` and stores no credentials. The ordinary request deadline includes response-body reads and the size-limit probe. The default handler interrupts a synchronous read by closing the incomplete response. A caller-provided synchronous response stream must unblock reads on disposal.
- **Transport behind an interface**, so a gRPC transport can be added later for desktop and server-to-server use.
  Browsers reach gRPC only through gRPC-Web (one-shot calls and server streaming only), so HTTP and JSON stay the default.
- Later: change notifications over WebSockets or server-sent events.

### Named server actions

 `MapAction<TArgs, TResult>(name, handler, jsonContext, policy)` maps `POST {base}/v1/action/{name}`; the
client calls it with `RunServerActionAsync`.

- **Order:** the whole pipeline runs first (user, model fingerprint, request id, body size, identity, companies, request
  authenticator); then the name is looked up and the policy evaluated, and only then are the arguments read. An unknown
  action, an invalid name and a caller outside the policy all answer 403 `SPO1168`, whatever the body.
- **Names** match `^[A-Za-z][A-Za-z0-9_.-]{0,63}$`. A policy is required. Arguments and results are DTOs of the
  application's source-generated JSON context; an entity type anywhere in them is refused at startup (`SPO1228`).
- **Arguments** are read at most 32 levels deep, without duplicate or unknown members, within `MaxBodyBytes`.
- **One transaction:** the handler runs in one `ExecuteInTransactionAsync` block of the request's server ObjectSpace,
  under the caller's context. It can lock with `GetForUpdate` and write with `CommitChangesAsync` in that block.
  A failure rolls everything back and writes no marker.
- **What is stored:** the request log marker (state 2) holds the action's name, the SHA-256 of the body and the
  serialized result, capped by `MaxActionResultBytes` (16 KiB; a larger result fails the action). The marker is
  written inside the action's transaction. A repeat with the same request id and body answers the stored result
  without running again; another body or action is `SPO1222`; an id voided by `outcome` is `SPO1223`. `outcome`
  answers an action's id as committed with no rows.
- **Retention:** results are kept for `RequestLogRetention` (24 hours by default) plus the hour a request id may run ahead
  of the server's clock, then purged. **Put no secrets in action results**: they are stored at rest in the request
  log for that time. Erasing personal data (a person's erasure or a retention erase) does not reach the request log:
  a result that holds personal data stays readable there until it is purged.
- On a lost answer the client sends the same request again with the same request id, once. A caller can also
  repeat it with `SpoServerActionOptions.RequestId`.

### Application items on the context

Guide and limits in [site/middle-tier.md](../../site/middle-tier.md#application-items-on-the-context).
`SpoMiddleTierOptions.UseContextItems` adds the application's items to the request's context after every check and before the operation.

- **Authority:** the items come from the server's function only. The `session` request has no member and a change set no item field.
- **Two kinds:** server only (any type), and shared, which also travel in the `session` answer as
  `items: [{ "key", "kind", "set", "values" }]`, `kind` one of `boolean`, `int32`, `int64`, `decimal`, `string`, `guid`, `dateTimeOffset`,
  `dateOnly` (`set` true only for `string`, `guid`, `int32`), values in the wire forms below. No type name travels, so nothing polymorphic is
  read. The member is absent without shared items. The client checks keys, count, kinds, forms and duplicates (`SPO1200`).
- **Scope of its own:** the function gets a new DI scope whose ObjectSpace has the caller's context without items. An operation refuses a request
  scope whose ObjectSpace was created before the pipeline set the request's context (`SPO1225`).
- **Sealed contexts:** the security package's context takes the items through an internal Core seam and stays the same sealed context;
  narrowing it drops them.
- **Not run** for the ping and for `outcome` without a company in company mode, so a lost commit can always be settled.
- **Reserved:** keys starting with `spo.` are Frelis SPO's own, so a remote request carries no audit reason or correlation item.

### Values on the wire

| Type | Form |
|---|---|
| `decimal`, `long`, `ulong` | string (no precision loss in JavaScript clients) |
| `DateTime` | ISO 8601 with its kind; `DateTimeOffset` with offset |
| `DateOnly`, `TimeOnly` | ISO 8601 date and time |
| `Guid` | string |
| enums | underlying value |
| `byte[]` | base64 |
| not granted, or unchanged | absent, which is distinct from `null` |

File content goes through separate streamed endpoints. Large results stream; request bodies are decompressed
within a size bound. W3C `traceparent` links client and server traces, with no values in them.

### Rules fixed while building

- The client asks the server for its session when the ObjectSpace is created, not on the first call, because the sealed context is fixed at construction.
- The client does not run the local LINQ translator; it encodes the query and refuses shapes it cannot send (SPO1216), while storage and collation checks happen on the server, which answers SPO1013 by the local translator's own rules with its provider's dialect. A `decimal` constant that does not fit its field's declared precision and scale is the model's rule, not the database's, so the client refuses it with SPO1013 before the wire.
- `SpoRemoteQuery` carries `Keyset = true` for every `ToPageAfter` page, including the first, so the server can tell it from `Take(n)`, and a keyset answer has at most the page size in rows and a continuation. The server signs the continuation with the data layer's cursor keys (HMAC-SHA256; required outside Development, so every server instance accepts it, `SPO1229`), dates it (a cursor older than `CursorLifetime`, 24 hours by default, is expired, `SPO1283`) and binds it to the query, the caller's scope and the caller's user id (another user's cursor is `SPO1284`). A cursor holds the values of the last row's sort keys, so it is signed, not secret; the field grants of the sort are checked before it is decoded. A sort or a filter through references joins the targets as a local query does; a target row the caller cannot read reads as missing (NULL), and a field of the target the caller may not read is `SPO1169` naming the target's entity.
- `First` is sent as a list read with `Take = 1` and `Single` with `Take = 2`, each plus the number of objects pending delete, and the client applies the First and Single rules.
- The refresh route returns soft-deleted rows as rows, and `Gone` means only that a row is missing or hidden.
- A load of a collection sends `IncludeDeleted` as the opposite of "hide deleted", and a many-to-many answer carries its links as `[ownerKey, targetKey]` pairs.
- A scalar answer may be a wire value or a plain value, and the client decodes it by the terminal's type: `Count` as int, `LongCount` as long, `Any` as bool, `Sum` of integers as long, `Average` as double (decimal for decimal), `Min`/`Max` as the column type.
- Hardening from the security review of 2026-11-24: `MaxPageSize` is one row budget per answer, the rows of a load or an include counted with the query's own, and a load or include past it is SPO1210, read with one row past what is left, never a shorter list; a query may ask for `MaxPageSize + 1` rows (the look-ahead row of `ToPage`) and no more, a scalar (`Count`, `Any`, an aggregate) after `Take` too, by design: a `Take` above `MaxPageSize + 1` is SPO1210 where a local query counts any page; a company-mode answer reads the companies of its rows together, not one statement per row; a tenant-mode identity without a tenant (SPO1144) and a company-mode request without companies (SPO1145) are refused before any ObjectSpace; an object or array where a wire value belongs is SPO1200.
- Commit route hardening: a delete or restore entry needs every class its aggregated cascade can reach (each class below a target included) exposed for `Delete` or `Update`, checked over the model before any ObjectSpace (SPO1215, the same answer whether owned rows exist or not); the change set's request id equals `Spo-Request` and an `outcome` asks only about a UUIDv7 (SPO1200); a client's insert carries only the fields its code set (`AfterConstruction` included) and a field the caller may not write is refused whenever it is carried, whatever its value, as `SpoAccessDeniedException` with `spo.field-not-granted`, as locally (a server-owned field stays `SpoFieldRefusedException`, SPO1218); what a delete blocked by referrers (SPO1110) and a key held by a soft-deleted row (SPO1071) carry is under error details below; what a server `OnSaved` or `OnDeleted` leaves pending is discarded at the end of the request and logged at Warning, never committed.
- Wire and retry hardening: a `null` element in an include, sort or select list or among a change set's entries is a malformed body (400, SPO1200), not a server fault; the includes (16), sort keys (8) and selected paths (64) of a query each have a fixed bound checked with the other request limits, before the allowlist, so an over-long list is SPO1210 whether or not the entity is exposed (`MaxInItems` bounds the other lists: `In` lists, load and refresh keys). The `SPO1191` rule above holds on every route: a server hook or a named action that reads a mistyped derived reference gets the error only for a class the caller may read (exposed for `Read`), an empty reference otherwise. `RunServerActionAsync` repeats once, with the same request id, an answer that is lost, a 2xx whose body is not the result's JSON, or a server `SPO1014`, and never after the caller's token is cancelled.
- The company of a saved insert: the server's `Saved` answer row of a new company-owned row carries `Company` (the one it was stamped with: the current company, or the owner's for an aggregated child), the client checks it against its active companies like any answer row and keeps it, so `GetCompanyOf` after `CommitChangesAsync` is local with no refresh round trip, also on a browser or async-only host.
- A reference typed to a derived class whose key holds a row of another class of the hierarchy: the client gets `SPO1191` (code only) only when the caller may read that class (exposed for `Read`; the row itself passes the caller's filters, tenant and company in the server's load). For any other caller the reference loads empty, exactly as for a key no row holds, so the error cannot be used to find out that a row exists.
- The client refuses a row (SPO1200) before touching any object when it lacks a field that a field rule cannot withhold (key, version, system fields, references, or any field without a read rule), has a duplicate or unknown field, is of the wrong class or company, or is a soft-deleted row that was not asked for.
- Client answer checks: every answer row (read, saved entry, created) with an empty `Guid` key or entity id (an empty text key is a row the database holds, which loads and saves as locally), a company outside the active ones, or of an abstract class is SPO1200 before any object is touched; rows a server hook created are decoded as read rows; a row lists the fields the caller may not read in `withheld`, so a field a server hook changed on the client's own object reads as not granted (SPO1169) instead of keeping the client's value. The model fingerprint covers value type members, the soft delete and versioning each entity has in effect and the tenant and company mode; value type members travel by their packed field numbers. `ToPage` takes the smaller of the model's and the session's `MaxPageSize`; `ToPage` with totals and chunked streaming are refused (SPO1216) before any read.
- Query parity: a remote query gives the answer or the refusal of the local one. `Count`, `LongCount`, `Any` and the aggregates after `OrderBy`, `Skip` or `Take` answer over the page; an aggregate over a column that does not compare in SQL (a `decimal` stored as text on SQLite, a `DateTimeOffset` stored as `TextRoundTrip`) is SPO1013 before any read, decided by the local translator's rule, and travels with the entity id and field number of the column (an exposed class only), so the client names the column from its own model. Members of a complex value type travel by their packed field numbers in filters, sorts and projections; a whole value compares with `==` or `!=` as the AND of its members, and `HasValue` as a null test of them. A projection over a class of a hierarchy runs on the server. A related load or include under the row budget counts the page's parameters (an offset and a row count on SQL Server) when it splits its keys under the provider's parameter limit.
- Commit and request parity: a filter names a reference's `[SpoKeyOf]` property (`o.CustomerId == key`) as the reference's own column, as locally; a projection before `Count`, `LongCount` or `Any` is not sent, as it changes no count; an enum field travels in its underlying type's form (a `uint` enum as a number), never widened to the stored `long`; a keyset cursor text that no server issues (empty, longer than 1,024 characters, outside the unpadded base64url alphabet) is the invalid cursor (SPO1282) on the client before the wire, and a raw request with one stays SPO1200; a committed soft delete puts the flag, time, user and version the server stamped on the object before it leaves the ObjectSpace, and a failed or cancelled one keeps it tracked and unchanged; the request log's marker time is whole microseconds whatever the provider; a sort by a column that does not compare in SQL (or an enum stored by its camel-case name) is SPO1013 before any read, for a list and a scalar alike, by the local translator's rule (`QueryTranslator.Orderable`) with the server's dialect, with the entity id and field number of the column.
- The write filter of an update or delete is checked on the server against the row as stored, since the values a client loaded do not travel: a row the filter of its operation hides is SPO1168 and nothing is written, also where the row was hidden after the client loaded it without its version moving (SQL outside the ORM, or a class without versioning), where a local ObjectSpace passes its in-memory check on the stale object and its keyed statement finds no row (the concurrency error or row missing). A write the local filter denies is never allowed remotely.
- `FindObject` sends the key as its sort, so the first match is the one with the smallest key, as locally; `First` stays unordered as above.
- Statements on the server: a remote call runs its checks as statements of its own, so it runs more statements than the same local call, never fewer rules. A load by owner keys reads the owners by key under the caller's read filter first. A commit reads every row of its change set by key under the caller's filters before it applies the values, and runs the commit's own reads (an aggregated cascade, the delete guard) again in the server's ObjectSpace, after the client loaded over the wire what its own commit needed; a retried commit reads them again. Each commit also reads and writes its request-log marker, which the trace names by the `spo_requests` table, never by a class; a get by key is traced as a get.
- A client model has no provider: no connection to open or close, no typed row path (the change set reads values through the properties' getters), no statement cache, `FindObject` plan cache or per-row allocation budget of its own, and the test seams of a local ObjectSpace (`KeyedLoad`, the in-memory filter evaluator's `Watch`) do not reach the server's ObjectSpace, which each request builds. The server answers a get, a `FindObject` or a load as a keyed read or a query of that local ObjectSpace, whose caches and allocations the local suites measure.
- A constraint violation travels as its code, its entity id and the field numbers of its columns, never a table, index or column name; the client names the table, the columns and the model's index or foreign key from its own model, and a name only the database knows (a constraint renamed outside the model) does not travel.
- The server's own uncertain commit (its database's `COMMIT` failed or its acknowledgement was lost) answers `SPO1014`, and the client settles it with `outcome` as a lost answer, since the marker was in that transaction: a commit that happened returns its result, one that did not is `SPO1223` with the changes kept, and only when `outcome` cannot settle it either is it `SpoCommitUncertainException`, whose inner exception is the client's exception for the server's answer, never the server's own.
- With `KeepSuppliedAuditTimes` a remote commit keeps no supplied audit value: an audit time or "by" value the code set (by the local commit's rules: not default on an insert, changed on a later write, a `DeletedBy` on a soft delete) is refused on the client before the wire with `SPO1218` and its field number, as the server refuses every server-set field; without the opt-in the server stamps them as a local commit does. An import that keeps audit values runs on the server.
- The "by" columns of a remote commit always hold the caller's user id, because every request has an authenticated user (step 1 of the pipeline); a local ObjectSpace without a user stores NULL.
- A keyset cursor that cannot be issued (`SPO1285`) travels with the entity id of the queried class, so the client names the class as locally.
- Hooks in remote mode: a hook without a side (`Both`) runs on the client before the request and again on the server's copy of the object, so a hook with an effect outside its object runs twice. A `Server` hook, and the server's run of a `Both` hook, get the server's copy, never the client's instance: what such a hook changes on the client's objects or reads from client-side state is not part of the commit.
- The server runs every commit as an async commit: a server hook's async form runs whatever form the client called, and a sync client commit is not refused (`SPO1082`) for an async-only server hook. A client hook keeps the local rule.
- A failure inside a server hook is the server's own error: an exception the hook throws, a `Cancel()` of the server's ObjectSpace, a call or a change the commit refuses from a hook (`SPO1085`, `SPO1086`, `SPO1124`, `SPO1125`) and a driver exception the server cannot map answer `SPO1225` with a log entry on the server, and the commit rolls back; the client throws `SpoMiddleTierClientException` and keeps its changes as before the commit. A hook's rejection is `SpoCommitRejectedException` (`SPO1081`) with one rejection: code `spo.not-reported`, no text, and a new untracked instance of the entity, since the server sends neither the hook's code and text nor which object it rejected. The exception is a security package code from a fixed list (`SPO1304` to `SPO1309`), which travels as the rejection's code; where no instance can be built (a security class is never exposed), the client throws `SpoMiddleTierClientException` with that code.
- A failed remote commit changes nothing on the client's objects: what the server set during it (a sequential number, a version, audit values, what a server hook set) never reaches them, so no change notification is raised for it. The server records the changes of a change set's objects whether or not a server change sink is set, since the commit answer carries them.
- A remote ObjectSpace's `Context` is a new sealed context built from the session answer: the identity's user, roles, the tenant in tenant mode and the companies in company mode. The instance a caller passes, its items, and a tenant outside tenant mode reach neither side (items come from the server's `UseContextItems` only), and the context always has a user (step 1). What the server keeps per ObjectSpace (query filter and field access answers, caches) lives in the ObjectSpace each request builds, so a query filter is asked again on every request.
- `Cancel()` reaches a remote call in flight, as it reaches a local call at its next statement: the client ends the request, and the server's call stops at its next statement boundary once the abort reaches it. A cancelled commit then asks `outcome`, whose void marker the server writes in a transaction of its own; a commit the server finished first returns its result.
- Where the client may not block, a sync call is `SPO1091`; outside a real browser (a mobile platform, or a host marked as a browser) the message names the platform, since the call is an HTTP call, not a database call.
- Error details: a commit failure that names a row of the change set (a conflict, a lost row, a delete blocked by referrers, a constraint violation) carries the entry's index, and the client names the row's key and its own tracked object (`Object`) from what it sent; a key the caller did not send never travels. A denial (SPO1168) carries the class (an exposed one), the write and the reason code, which is a stable code by contract (a reference to a hidden row and to a missing one share `spo.reference-not-readable`). A delete blocked by referrers (SPO1110) names the exposed referring classes, with the keys the local guard lists for a class exposed for read; the count of hidden referrers does not travel (`HiddenCount` is 0). A key held by a soft-deleted row is SPO1071 only for a caller who may read that row (its class exposed for read and the row through the caller's filters, read again after the failure); for any other it stays the plain SPO1028. A filter comparison the local translator refuses travels with the entity id and field number of its column, as a refused sort does.
- Query and commit parity: a query is encoded inside its call, so a captured value that queries the same ObjectSpace is the concurrent use (SPO1010) as locally; a member of a captured object (`other.Id`) is a value; a `[SpoKeyOf]` property and `x.Reference.Id` sort and project as the reference's column; a filter path into a class of a hierarchy is SPO1013 on the client naming its last member, and a cast to a narrower class without `OfType` names the member it reads. A restore carries the other fields the client changed and saves them in the same update. The sequential number rules run on the client too, and the server refuses a frozen series field only when its value changes.
- Not sent yet : `OfType` and an `is` type test on a hierarchy are SPO1013 on the client, naming `OfType` or `TypeIs`.
- Members a remote ObjectSpace refuses with `SPO1216` naming the member, before anything is sent and before the call is entered: `ExecuteInTransaction` and `GetForUpdate` (a transaction or a lock never spans requests; a named server action runs them); `Purge`, `IgnoreFilter` and `AcceptSuppliedNumbers`, with `SetNextNumber` and `CheckNumbers` (number administration runs on the server); `ExecuteUpdate` and `ExecuteDelete` (bulk statements), `SqlQuery` and `ExecuteSql` (raw SQL, step 3 above) and `ToSqlString` (no SQL text travels); `WithoutHooks`; in a query `Join`, `GroupJoin`, `GroupBy`, `SelectMany` and `Distinct` (member-path projections only) and a filter that reads a context value (the server fills it from the identity); the totals form of `ToPage` and chunked streaming (above). Not sent yet, and refused the same way: the streaming `AsEnumerable` and `AsAsyncEnumerable` (one reader held open for the whole loop; `ToList` or `ToPageAfter` instead), `CreateServerCollection` (a second connection of its own; `ToPage` or `ToPageAfter` instead) and a sort with a comparer (the culture collation of the local translator, `SPO1236` locally for an undeclared culture). On the client factory, `CreateSystemObjectSpace`, a named data layer and `SpoObjectSpaceOptions.Context` are refused the same way.

## Web API: `UseWebApi()` and `UseGraphQL()`

Neither library is put on `IQueryable`: no automatic filtering or projection through the query provider, the path that
leads to over-fetching and client evaluation. Their parsed query trees are mapped to the filter tree and its checks,
and the same pipeline runs.

- `UseWebApi()`: OData v4 per exposed entity (`$filter`, `$select`, `$expand`, `$orderby`, `$top`/`$skip`, `$count`),
  create, update with `PATCH`, delete, ETags from the version field with `If-Match` required on `PATCH` and `DELETE`.
  Server-driven paging with a next link; a maximum expansion depth and node count. Each `$expand` level applies the
  target's filters. `$select` leaves out fields the caller may not read; naming one explicitly is an error. Not in the
  first version: `$batch`, `$apply`, deep insert.
- `UseGraphQL()`: a schema built from the model metadata (no reflection on the mapping path); queries with filtering,
  sorting and cursor paging; mutations that run a commit and return the commit result; batched loaders against N+1
  queries; limits on depth, cost and aliases; introspection off outside Development. Not in the first version:
  subscriptions. It uses a proven GraphQL server package in this optional package only: the reason is a hardened
  parser and validator, the package goes on the port list and in the third-party notices, and its trimming and AOT
  support is stated as that package supports it.
- Whether `$metadata` and the GraphQL schema need authentication is decided in the design review; the default is yes.
- Both can run in one application.

## Paging

There is no default page size: a query without one is bounded by `MaxPageSize` (1000 by default, a
server option) and fails with SPO1210 past it, never a silently shorter list. `MaxPageSize` counts every row of an answer,
its loads and includes too; a query may ask for one row more, the look-ahead row of `ToPage`. As locally, a query
without a sort or a skip sends no `ORDER BY`; with either, the key is appended to the sort as a tiebreak. A count or an aggregate after a sort or a page answers over the page. Keyset
cursors for the middle tier and GraphQL, a next link for OData; the .NET client follows continuations itself.

A projection of member paths (`Select`) is answered as values, one per path and row, in the order of the paths; the client builds the result objects, and a computed selector is the local translator's error. The same bounds as rows apply (an unpaged projection reads at most `MaxPageSize` rows and fails with `SPO1210` past it), each class on a path must be exposed for read and each field granted (`SPO1169`). Substring search (`Contains`, `EndsWith`) is opt-in per entity with `SpoRemoteAccess.Search`: checked on the entity that declares the field, with `MinSearchTermLength` and `MaxSearchClauses`.

## Security on the middle tier

When the served model enables `UseSecurity`:

- **Sealed contexts (`RemotePipeline`):** the middle tier never calls `SpoExecutionContext.Create` itself. Instead it delegates the
  `MapIdentity` result and selected companies through the internal Core seam (`ISpoContextAdmission.SealRemoteAsync`) to the model's
  security service (the middle-tier package takes no reference to `Frelis.SPO.Security`). In external mode the mapped roles and allowed
  companies are sealed; in built-in mode the mapped `UserId` must be the `Guid` key of an active `SpoUser`, mapped role names are ignored
  in favor of stored role assignments, and allowed companies are intersected with `spo_user_company` (refusing unknown/inactive users with
  `SPO1207`). Starting a host with `UseSecurity` on the served model and no registered security service fails closed at startup (`SPO1370`).
- **Rule enforcement:** every route that opens an ObjectSpace (`read`, `scalar`, `commit`, `outcome`, `action/{name}`) runs under the
  sealed `SpoSecurityContext`, so query filters, write gates, protected fields (`SPO1169`/`SPO1168`), and commit-time version re-checks
  apply over the wire. The security tables stay off the allowlist.
- **Permission snapshot (`POST /v1/permissions`):** read-only route using the same headers, model fingerprint, and company selection. It
  answers the caller's own permissions per exposed class (`Read`, `Create`, `Update`, `Delete`, `Search` as `Denied` / `SomeRows` / `AllRows`),
  protected fields with read/write denials, and held named operations at the tenant's security version, refusing unsealed contexts (`SPO1295`).
  It never exposes unexposed classes, role names, rule criteria, or other users' data. The client caches the snapshot per token and company
  and drops it when any response carries a newer `Spo-Security-Version` header. The snapshot is a UI hint only, never a security boundary.

## Examples

Two runnable samples per package:

1. **Built-in security:** `UseSecurity()` with users and roles; the host issues the token.
2. **Bring your own identity:** the application's own authentication (ASP.NET Core JWT bearer) and
   `UseSecurity(o => o.ExternalIdentity())` with rules and roles on the identity it supplies.

There is no sample without security: a sample is the code people copy.

## Measured, not claimed

Before the first preview of these packages, a benchmark of the round trips that matter: get by key, a filtered list, a
commit of one object with a sequential number and its result back, and a commit of 100 objects. Numbers go into the
release notes with the machine and versions.

## Not here

Offline synchronisation, a change feed (10.2), client-side query evaluation, server rules written in the client,
a reference-data cache on the client (the identity map only; a later cache would be keyed per identity, tenant and
company and wait for the change feed; conditional reads with ETags are a cheap first step).

## Defaults to confirm in the design review

1. Filter limits: depth 16, 100 nodes, `In` 1000, `Any` nesting 2; all configurable.
2. Named server actions as described above.
3. Paging as above.
4. Authentication on `$metadata` and the GraphQL schema: required.
