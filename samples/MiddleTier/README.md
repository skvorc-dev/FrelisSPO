# Middle-tier sample

A server and a console client that use the same ObjectSpace API over HTTP and JSON. The server is an ASP.NET Core
application with its **own** JWT sign-in; Frelis SPO's middle tier only sees the validated principal and maps it to an identity.

| Project | What it is |
|---|---|
| `../SpoExample.Module` | The shared model assembly for the console, migration, middle-tier and platform examples: the business objects (`Product`, `SalesOrder`, `InternalNote`, among others), `SampleModule`, and the action's argument and result types with their source-generated JSON. Server and client reference it, and the client works with the same classes through a remote ObjectSpace: no DTO layer. Both sides build the same model; the client sends its fingerprint with every request and the server refuses a different one. |
| `Server/` | `SpoExample.MiddleTier.Server`: the ASP.NET Core application. |
| `Client/` | `SpoExample.MiddleTier.Client`: the console client; `ClientFlow.cs` is the whole flow, `Program.cs` only starts it. |

## Run it

The JWT signing key is never in the repository. Set it once as a user secret (any random string of at least 32 characters):

```bash
dotnet user-secrets set "Jwt:Key" "$(openssl rand -base64 48)" --project samples/MiddleTier/Server
```

Outside Development use the environment variable `Jwt__Key` instead. Without a key the server stops at startup and says so.

Start the server in one terminal (a SQLite file `middletier-sample.db` is created in the current directory and filled with a few
products and orders on the first start; delete it to start again):

```bash
dotnet run --project samples/MiddleTier/Server --urls http://localhost:5080
```

Run the client in another:

```bash
dotnet run --project samples/MiddleTier/Client
# or: dotnet run --project samples/MiddleTier/Client -- http://localhost:5080 alice alice-demo
```

The demo users are `alice` / `alice-demo` (role `staff`, may run the action) and `bob` / `bob-demo` (no role). They are demo data in
code; a real application uses its own user store.

`SpoMiddleTierClientOptions.Timeout` covers both the request and its response body. For a synchronous read this is guaranteed with the client's default HTTP handler only (since `0.1.0-alpha.7`). The sample sets its own handler chain (`LosingHandler` over a `SocketsHttpHandler`), so it does not show that guarantee. The response stream of a custom handler must interrupt a pending synchronous read when it is disposed.

## What the client shows

The client opens a remote ObjectSpace from its scoped factory. If you run several operations in parallel, open and
dispose a separate ObjectSpace for each operation. Each one uses the same bound client model.

Output of one run (the ids, the numbers and the token length differ):

```text
Sign-in   alice: got a token of 259 characters
Filter    3 open orders of customers starting with A: #1 Acme 50.0, #5 Acme 200.0, #9 Acme 350.0
Search    3 orders of customers containing "lob" (SalesOrder is exposed with Search)
Products  5 read-only products, first: Cable
Paging    12 orders in 3 pages of 5, numbers 1..12
Commit    inserted order #13 for Client Sample Ltd
Outcome   answer lost, request 01a20e99-9850-7966-888b-ca81a685fe6b: the server says Committed
Action    MarkPaid: order #13 is now Paid, total 120
Refusal   InternalNote is not exposed: SPO1215
```

| Output line | What happens | Where it runs |
|---|---|---|
| `Sign-in` | `POST /auth/login` returns a JWT. | Server: the application's own endpoint. Client: sends the token as `Authorization: Bearer`. |
| `Filter` | `Where(Status == "Open" && Customer.StartsWith("A")).OrderBy(...).ToListAsync()` on `SalesOrder`. | The filter is built on the client, travels as data, is checked against the model and the allowlist on the server, and runs as SQL there. |
| `Search` | `Customer.Contains("lob")`. | Substring search (terms of at least 3 characters) is refused (`SPO1220`) unless the entity is exposed with `SpoRemoteAccess.Search`; `SalesOrder` is. |
| `Products` | A list of the read-only `Product`. | The server exposes it with `SpoRemoteAccess.Read`; a commit that changes it would be refused. |
| `Paging` | `ToPageAfterAsync(cursor, 5)` until no cursor is left. | Keyset paging; the server signs the cursor (configured cursor key) and binds it to the user. |
| `Commit` | Creates a `SalesOrder` and commits. | The change set goes to the server in one request; the sequential `Number` is assigned in the server's transaction and comes back in the answer, so the client object has it without a reload. |
| `Outcome` | The answer of a second commit is dropped on purpose, and the network stays down until the client has given up asking. | The server committed; the client cannot know, throws `SpoCommitUncertainException` with the request id and asks `GetCommitOutcomeAsync`, which reads the server's request log (`Committed`). |
| `Action` | `RunServerActionAsync("MarkPaid", ...)`. | A named action: the handler runs on the server in one transaction behind the ASP.NET Core policy `Staff`; the client sends arguments and gets a typed result. |
| `Refusal` | A query on `InternalNote`. | In the model, not in the allowlist: refused with `SPO1215`. |

## What runs where

- **Server only:** the database (SQLite), the allowlist (`Expose`), `MapIdentity`, the named action, the request log, the cursor keys, the signing key, and the server-side enforcement of model rules. Hooks run on their declared sides, with an unmarked hook running on both sides. The client never gets a connection string.
- **Client only:** building queries and change sets, the local tracking of objects, the token callback.
- The sample uses the default Basic audit level. Since `0.1.0-alpha.7`, a model configured with `UseAudit(SpoAuditLevel.Reads, ...)` also writes read audit entries on the server under each caller’s identity, including pages, includes and loads. Audit storage and failure mode are server settings. See [audit](../../site/audit.md#level-reads).
- **Sample-owned authentication:** the sign-in endpoint and demo user store live in `SampleAuth.cs`. The host can replace them with its identity provider or use Frelis SPO's built-in user and sign-in services (alpha.6). The host supplies its authentication scheme and `MapIdentity` that turns validated claims into `SpoRemoteIdentity`.

## Test and benchmark

`tests/Frelis.SPO.Tests.MiddleTier.Sample` starts this server in process and runs the client flow once; it runs with the normal test suite. The in-process server closes each request scope before completing the response so
the test can remove its SQLite database after shutdown.
The round-trip benchmark (remote against local) is in `benchmarks/Frelis.SPO.Benchmarks.MiddleTier`:

```bash
dotnet run -c Release --project benchmarks/Frelis.SPO.Benchmarks.MiddleTier -- --filter "*"
# a full run takes about 12 minutes (the default job plus a dry one); filter with e.g. --filter "*GetByKey*"
```
