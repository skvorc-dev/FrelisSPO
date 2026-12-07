# Conformance suite

Shared, abstract xUnit classes that every provider runs. This project is a library, not a test project: it has no runner, so
the provider's test project runs the suites.

To plug a provider in (see `tests/Frelis.SPO.Tests.SQLite/SqliteConformance.cs`):

1. Derive `ProviderDatabase` (one database, schema or file per test, removed on `Dispose`) and `ProviderFixture` (creates it).
   Everything provider-specific lives there: raw SQL access, key literals, schema inspection, the value-error type.
2. Derive one concrete class per suite: `public sealed class XTests(MyFixture f) : Conformance.XTests(f), IClassFixture<MyFixture>;`
3. If the server may be missing, add `[assembly: ConformanceEnvironment(typeof(MyEnvironment))]` with a static `SkipReason`
   property; the suites then skip with that message. Return `null` when the suite can run (and never skip in CI).

Raw SQL in the suites uses double-quoted identifiers and neutral `TEXT`/`INTEGER`/`BLOB` column types in hand-written DDL
(`ProviderDatabase.Ddl` translates them). Tests that need a provider-only seam stay in that provider's test project.

A provider that is still being brought up can list known failures: give the environment type a static
`IReadOnlyDictionary<string, string> KnownFailures` from `Suite.TestName` to the reason. Those tests are skipped with
"Known failure: <reason>"; keep the list in that one place and delete entries as the tests start to pass.

## Running the suites remotely (card P1.F26.12a)

`tests/Frelis.SPO.Tests.Remote` runs the same suites through the middle tier: a `RemoteFixture` wraps a provider's fixture, and its
`RemoteDatabase` serves each model a suite opens from an in-process ASP.NET Core test server over the same real database. The ObjectSpace
the suite gets is a middle-tier client's (same definition, no provider); raw `Execute`, `Scalar`, `Rows` and the schema helpers still reach
the database directly, so a suite checks what the server wrote. The server exposes every entity of the model for every operation and for
substring search, with limits high enough for the suites' data; the identity is the suite's execution context (user, tenant in tenant
mode, roles, companies in company mode), or the user `conformance` without one.

To run a suite remotely, derive it once more in the provider's test project against that provider's remote fixture, in the `.Remote`
namespace (see `tests/Frelis.SPO.Tests.SQLite/SqliteRemoteConformance.cs`):

```csharp
public sealed class SqliteRemoteFixture() : RemoteFixture(new SqliteFixture(), providerHoldsConnection: false);
public sealed class QueryTests(SqliteRemoteFixture f) : Conformance.QueryTests(f), IClassFixture<SqliteRemoteFixture>;
```

Run them with `dotnet test tests/Frelis.SPO.Tests.SQLite --filter "FullyQualifiedName~SQLite.Remote"`. PostgreSQL and SQL Server skip
without their server, as for the local run.

**Skips are named, never silent.** A fixture type may have a static `KnownFailures` dictionary like the environment's; it skips a test only
in the classes that use that fixture (`[ConformanceFact]` and `[ConformanceTheory]` find it through their discoverers), so the same suite
still runs locally. `RemoteKnownFailures` is that list for remote mode, keyed `Suite.TestName` or `Suite.*`, and every reason starts with
its kind: `SPO1216: <member>` (or `SPO1220`, `SPO1013 (client)`) for what a remote ObjectSpace refuses by design, `remote design` for a
deliberate difference (server hooks, the server-built context, the error envelope), `fixture` for what this fixture cannot show (the
statements run on the server), and `remote bug` for an open product bug. Delete an entry when its test passes. Suites about the schema and
migrations are not run remotely: they open no ObjectSpace worth sending over the wire. A suite's tests use `[ConformanceFact]`
or `[ConformanceTheory]`, never plain `[Fact]`, so that they can be skipped by name.

With `SPO_REMOTE_DIAG` set to a file path, the test servers append their errors (the exception behind an `SPO1225`) to that file.

### The remote tier's own tests (card P1.F26.12b)

`tests/Frelis.SPO.Tests.Remote` also holds abstract classes that only make sense over the wire; each provider derives them in
`*RemoteTierTests.cs`:

- `RemoteIsolationTests`: the isolation rows of the remote tier (two tenants × two companies): the query and list paths, owner keys and
  keys of another cell, links, includes, and the server's allowlist; a hidden row answers exactly as a missing one.
- `RemoteHostileTests`: the injection set sent raw, as a hostile client could: values, field names, operators, sort, select and include
  paths, LIKE escaping with and without the search opt-in, cursor text, keys, entity ids, field numbers, headers and JSON. Every answer is
  the cell's data or a typed refusal whose body holds no SQL, table, class or member name, and the database is unchanged.
- `RemoteAllowlistCascadeTests`: a commit or read that reaches an unexposed class through a reference, include, load, filter, sort, link,
  cascade delete or restore, or the classes below a hierarchy base, is refused as a whole with nothing applied.
- `RemoteBarrierTests`: a commit is held at each point of the server's commit (or `outcome` before its void marker) while the client asks
  `outcome`, in three release orders and many iterations, on the real database; `outcome`, the commit's answer and the stored row agree.

`IsolationMatrixTests` and the `Security` injection suites also run remotely; their cells open ObjectSpaces through
`ProviderDatabase.CreateFactory`, which the remote database serves. A theory row can be skipped on its own with the key
`Suite.TestName[firstArgument]` (the first argument must be a string).
