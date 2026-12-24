# Release acceptance checklist

Production releases come only on an LTS .NET, previews carry a preview tag, and a maintainer pushes to NuGet by hand.

- [ ] Built on an LTS .NET SDK (else mark as preview)
- [ ] Verified code, public API and tests correspond to the same commit
- [ ] Real-provider regression and SQL-injection tests pass
- [ ] Capability manifest accurately reflects supported behavior per provider
- [ ] README, samples and architecture match the release
- [ ] Breaking changes and compatibility notes published
- [ ] Third-party dependency/provenance and license notices checked
- [ ] Security review, docs validation and CI checks pass
- [ ] No confidential application names, secrets or unannounced legal claims
- [ ] Git tag and any published package are reproducible and traceable
- [ ] GitHub Release notes written
- [ ] NuGet pushed manually by the owner

## Package and provider verification

Build from a clean checkout of the candidate commit with the pinned SDK, locked dependencies and Python 3. Pack twice into separate
empty directories and check the package inventory and hashes before signing. CI or a second checkout can repeat the same
steps to verify the build independently.

```sh
dotnet pack FrankenSPO.slnx -c Release -p:RestoreLockedMode=true -p:WarnOnPackingNonPackableProject=false -o artifacts/packages
dotnet pack FrankenSPO.slnx -c Release -p:RestoreLockedMode=true -p:WarnOnPackingNonPackableProject=false -o artifacts/packages-repeat
python3 tests/PackageSmoke/verify_packages.py artifacts/packages --compare artifacts/packages-repeat
```

The check compares NuGet dependency groups with the committed inventory and central versions. Runtime libraries include
portable symbol archives with Source Link pointing to the public repository. The convenience and template packages contain
no runtime assembly and have no corresponding portable symbols. The SDK's unsigned archives are normalized before signing
so ZIP timestamps and generated metadata identifiers are reproducible. See [NuGet deterministic package guidance](https://learn.microsoft.com/en-us/nuget/create-packages/deterministic-packages)
and [Source Link guidance](https://learn.microsoft.com/en-us/dotnet/standard/library-guidance/sourcelink).

Use a fresh NuGet cache when repacking the same version. The three smoke projects restore their Frelis SPO references from
`artifacts/packages`.

```sh
dotnet run --project tests/PackageSmoke/Providers/SQLite -c Release
dotnet run --project tests/PackageSmoke/Providers/PostgreSQL -c Release
dotnet run --project tests/PackageSmoke/Providers/SqlServer -c Release
```

Set `FRANKENSPO_PG` and `FRANKENSPO_MSSQL` to the gate's disposable databases for live smoke runs. Set
`FRANKENSPO_PG_REQUIRED=1` and `FRANKENSPO_MSSQL_REQUIRED=1` in the required release gate so missing databases fail
the check. The localized satellite assemblies ship inside each main package, including compiler resources in Core.
The archive check requires German, Croatian and Spanish. The SQLite consumer verifies the same SPO error in all three
languages. The Hosting smoke restores the optional runtime modules.
Use `dotnet run --project tests/PackageSmoke/HostingApp -c Release -p:IncludeReleasePrerequisites=true` to check the
Tooling and Conformance package references in the integrated release checkout. Run the model-library, template and
conformance smoke tests there as well.

Before Tooling, Templates or Conformance lands on a draft branch, `verify_packages.py --available-projects` checks the
packages present in that checkout. The release check uses the complete inventory.

## Publishing order and owner steps

Reserve the `Frelis.SPO` package ID prefix before the first preview. Confirm the IDs and dependency order against the
[package inventory](../tests/PackageSmoke/package-inventory.json). Publish these groups in order and allow dependencies
to become available before publishing their consumers.

1. `Frelis.SPO.Abstractions`, then `Frelis.SPO.Core` with its generator, analyzers and code fixes.
2. `Frelis.SPO.Provider.SQLite`, `Frelis.SPO.Provider.PostgreSQL`, `Frelis.SPO.Provider.SqlServer`,
   `Frelis.SPO.Hosting`, `Frelis.SPO.Security`, `Frelis.SPO.MiddleTier.Client`, and `Frelis.SPO.Conformance`.
3. `Frelis.SPO.Security.AspNetCore`, `Frelis.SPO.MiddleTier`, `Frelis.SPO.Tooling`, the `Frelis.SPO` convenience package, and the
   `Frelis.SPO.Mcp` tool (it carries its own assemblies).
4. `Frelis.SPO.Templates` after the packages its generated project restores.

The owner checks the candidate tag, the release notes, and the signed artifacts before approving publication. Build the
release from the public candidate commit so debuggers can fetch its sources. Publish the matching symbols with each
library package and verify the resulting feed metadata.
