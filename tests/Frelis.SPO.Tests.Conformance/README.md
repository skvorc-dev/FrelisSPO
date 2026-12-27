# Frelis.SPO.Conformance

Run shared xUnit provider tests against a real database. Development pre-release for .NET 10.
[Read the provider guide](https://spo.frelis.dev/provider-guide.html).

Add the matching version from your local feed with `dotnet add package Frelis.SPO.Conformance --version {version} --no-restore`, then restore using the feed.
See the package-only example below for a reusable database fixture.

Use this xUnit package to run the shared Frelis SPO provider tests against a real database. Reference
`Frelis.SPO.Conformance` from your test project at the same version as the Frelis SPO libraries you are testing.
Your test project supplies the xUnit runner and owns the provider and database configuration. Record the conformance
package version with any test results you publish.

1. Derive `ProviderDatabase` to describe a disposable database, schema, or file and supply independent raw SQL access
   for verifying rows. Implement its abstract members first and override optional helpers for the suites you register.
2. Derive `ProviderFixture` to create the database and decorate it with `ConformanceProviderCapabilities`. List
   capabilities the provider can enforce. Discovery skips the suites that require an omitted capability and names
   the missing capability before opening a database.
3. Derive one concrete xUnit class per suite you plan to run. Start with the ObjectSpace and query suites.
4. If the server can be unavailable on a developer machine, add
   `[assembly: ConformanceEnvironment(typeof(MyEnvironment))]` with a static `SkipReason` property. It returns
   `null` when the tests can run. Configure your test gate to require the database.

```csharp
public sealed class ContractObjectSpaceTests(ContractFixture fixture)
    : ObjectSpaceTests(fixture), IClassFixture<ContractFixture>, IClassFixture<AuxiliaryFixture>;
```

See the [package-only SQLite example](https://github.com/skvorc-dev/FrelisSPO/tree/main/tests/PackageSmoke/ProviderAdapter.Conformance)
for the complete fixture and imports. The package smoke test compiles this class against the package. Use `ConformanceRequirements.ForSuite(typeof(ObjectSpaceTests))`
to inspect a suite's requirements. Suites that need specialized migration, renderer, or other internal runtime
integrations are appropriate once the provider offers those integrations. The [provider contract](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/architecture/providers.md)
documents the available seams. Raw verification SQL uses double-quoted identifiers and neutral types such as
`TEXT`, `INTEGER`, and `BLOB`. Override `ProviderDatabase.Ddl` to translate those types.

Copy your golden files to the test output under `Golden/` and call `GoldenFile.Verify(caseName, renderedSql)` with
parameterized command text. Set `SPO_UPDATE_GOLDEN=1` for a deliberate local update. The helper uses the calling test's
source directory for the updated baseline. Each provider owns its baselines.

## Building the package in this repository

Pack Abstractions, Core, the provider package and this project from the same commit to `artifacts/packages`. Use a fresh
NuGet cache when packing the same version again.

```sh
dotnet pack FrankenSPO.slnx -c Release -o artifacts/packages
dotnet test tests/PackageSmoke/ProviderAdapter.Conformance -c Release
dotnet test tests/Frelis.SPO.Tests.SQLite -c Release -p:UsePackagedConformance=true
```

`scripts/test-provider-package.sh` does the package-only example in one step, with its own package folder, as CI does.

The PostgreSQL and SQL Server test projects accept the same property. Supply their database configuration to run the
live suites. The regular repository build uses the same conformance assembly from its source project.

A provider that is still being brought up can list known failures: give the environment type a static
`IReadOnlyDictionary<string, string> KnownFailures` from `Suite.TestName` to the reason. Those tests are skipped with
"Known failure: <reason>"; keep the list in that one place and delete entries as the tests start to pass.

## Running the suites remotely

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

### The remote tier's own tests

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
