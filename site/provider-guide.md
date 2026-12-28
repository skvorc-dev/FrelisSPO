# Writing a database provider

<!-- spo-feature: provider_author_contract, provider_conformance_package -->
Available since `0.1.0-alpha.7`. Current pre-release: `0.1.0-alpha.10`.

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

`SpoProviderRegistry.Register` and `Keys` are public infrastructure for generated provider discovery and diagnostics.
Applications choose a provider through `UseProvider` or a provider-specific configuration method.

## Run conformance tests

The `Frelis.SPO.Conformance` package has shipped with the GitHub pre-releases since `0.1.0-alpha.8`. For a source build, pack it from the same checkout as the other Frelis SPO packages.

Reference `Frelis.SPO.Conformance` at the same version as your Frelis SPO libraries. Implement one `ProviderFixture`
to provision a disposable database and one `ProviderDatabase` to open an independent raw connection for verifying
results. Declare the provider's guarantees with `ConformanceProviderCapabilities`. A suite that needs an omitted
capability is skipped with that capability named in the test result.

Derive one xUnit wrapper per suite you run. Start with ObjectSpace and query tests, then add schema, injection, and
isolation coverage for the capabilities your provider implements. Record the package version with the results.
The [conformance README](https://github.com/skvorc-dev/FrelisSPO/tree/main/tests/Frelis.SPO.Tests.Conformance)
shows how to implement a fixture and run the test suites.

To try the package-only SQLite example, pack Abstractions, Core, SQLite and Conformance from the same checkout to
`artifacts/packages`. Run `dotnet test tests/PackageSmoke/ProviderAdapter.Conformance -c Release`. Use a fresh NuGet
package cache when repacking the same version.

Keep golden SQL alongside your tests and copy it to the test output under `Golden/`. Call
`GoldenFile.Verify(caseName, renderedSql)` to compare command shape and assert parameter order and values separately.
Review the diff when updating a golden file. Use the disposable-database fixture for tests of actual driver behavior.

Preserve applicable licenses and attribution for adapted source. Record its origin and license with your package and
see FrankenSPO's [third-party notices](https://github.com/skvorc-dev/FrelisSPO/blob/main/THIRD-PARTY-NOTICES.md) for
the repository's conventions.
