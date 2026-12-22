# Writing a database provider

<!-- spo-feature: provider_author_contract -->
Available since `0.1.0-alpha.7`. Current pre-release: `0.1.0-alpha.7`.

Put the driver adapter in its own library and put database provisioning and raw verification queries in a test project.
Reference `Frelis.SPO.Abstractions` from the adapter. Reference `Frelis.SPO.Core` from a test or application that builds
a model. The members, their guarantees, and the internal integrations available to the in-repository providers are
listed in the [provider contract reference](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/architecture/providers.md).

## Implement the portable path

1. Implement `ISpoProvider` and, if you support provider discovery, `ISpoProviderFactory`. Declare the capabilities you
   can enforce and report the engine's limits. Test that opening and disposing connections and transactions works on
   success, cancellation, and driver errors.
2. Implement `ISpoConnection` schema creation and checks, keyed reads, inserts, updates, and deletes. Keep each write on
   the supplied transaction. Verify that rollback and savepoints preserve the expected rows and that a version mismatch
   reports zero affected rows.
3. Translate `SpoQuery` into the native query language. Validate the identifiers against the bound schema, quote each
   component, and pass values as parameters. Apply predicates and paging in the database with the requested null ordering.
   Bind compound keys in primary-key order. Add projections, aggregates, and streaming where the provider can honor their
   contract. An unsupported operation returns its documented typed refusal.
4. Map constraint and retry errors to the public exception types. Keep driver messages in `InnerException` and use the
   typed error's sanitized message at application boundaries. Keep SQL, parameter values, and connection secrets out of
   application-visible diagnostics.

## Run conformance tests

The repository's shared tests live in
[`tests/Frelis.SPO.Tests.Conformance`](https://github.com/skvorc-dev/FrelisSPO/tree/main/tests/Frelis.SPO.Tests.Conformance).
The test fixture provisions a disposable database, returns the provider under test, and opens an independent raw
connection to verify the result. Run the CRUD and portable query tests first, then the schema, injection, and isolation
tests that apply to the capabilities you declare. Exercise quotes and SQL punctuation in bound values and verify that
only the intended rows match. The public `Frelis.SPO.Conformance` package is a follow-up.

For the adapter smoke test, pack `Frelis.SPO.Abstractions`, `Frelis.SPO.Core` and `Frelis.SPO.Provider.SQLite` from
the same checkout to `artifacts/packages`. Then run
`dotnet run --project tests/PackageSmoke/ProviderAdapter -c Release`. Use a fresh NuGet package cache when repacking
the same version. The adapter exposes the public provider and connection interfaces over a disposable SQLite
database and checks model activation, CRUD, schema checks, portable filtering, savepoints, and error construction.
After building `tests/Frelis.SPO.Tests.SQLite` in Release, run
`dotnet test tests/PackageSmoke/ProviderAdapter.Conformance -c Release` to exercise the shared ObjectSpace and query
classes through the package adapter.

Keep golden SQL alongside your provider tests. A golden test compares the command shape with the checked-in text and
asserts parameter order and values separately. Review a diff before updating its golden file. Keep the tests for
actual driver behavior in the disposable-database fixture.

Preserve applicable licenses and attribution for adapted source. Record its origin and license with your package and
see FrankenSPO's [third-party notices](https://github.com/skvorc-dev/FrelisSPO/blob/main/THIRD-PARTY-NOTICES.md) for
the repository's conventions.
