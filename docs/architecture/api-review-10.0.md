# Public API inventory for 10.0 preview.1

**Status: specified for preview.1 review.**

This draft prepares the preview.1 compatibility decision under D-64 and P1.F24.1. The owner approves the lock after the merge train. The current policy is [API stability](../api-stability.md).

[Download the public API inventory](api-review-10.0-inventory.csv) for every public or protected entry at the snapshot below, in package and assembly order. Filter by package, review label, or accessibility. Separate rows preserve overloads, property accessors, and API analyzer signatures. The [removal ledger](api-review-10.0-removals.csv) lists 145 historical removal records for comparison.

## Snapshot and labels

The inventory uses main at `26b6145da7f20668b0a5be11aa25e21eca0d3111`. The next main commit, `5ebd3006`, changes only the SQLite allocation test. The snapshot excludes held draft PRs.

Two later changes are not reflected in the rows or totals. The `Frelis.SPO.Tooling` package was added after the snapshot and is not listed. The policy also locked the [provider contract member index](providers.md#public-member-index) after it, so some of those signatures are still labelled experimental here. The current policy takes precedence.

- **Stable** identifies the signatures covered by the existing locked policy. The label describes the API contract already published in the policy. There is still no stable package release.
- **Experimental** is the review label for the rest of the visible surface. It includes both settling and explicitly experimental declarations under the [current policy](../api-stability.md), with the original commitments intact.
- **Editor-hidden** identifies `EditorBrowsable(Never)` on the declaration or an enclosing type. These entries are still part of the assembly compatibility surface, including those called by generated consumer code.

`PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt` provide the exact signatures. Every active line was matched against the Release assemblies using the repository's Roslyn Public API analyzer formatter. The comparison preserves nullability, excludes tombstones from the active list, and uses assembly attributes for editor visibility. No active entry had an emitted `ExperimentalAttribute` at this snapshot. The analyzer tracks the metadata generator and code-fix assemblies separately. Both are distributed in Core. The generator contributes 43 entries, and the code-fix assembly contributes zero tracked entries.

| Package | Types | Stable | Experimental | Editor-hidden | Active signatures |
|---|---:|---:|---:|---:|---:|
| `Frelis.SPO.Abstractions` | 368 | 116 | 3,189 | 113 | 3,418 |
| `Frelis.SPO.Core` | 69 | 63 | 765 | 0 | 828 |
| `Frelis.SPO.Hosting` | 3 | 0 | 40 | 0 | 40 |
| `Frelis.SPO.MiddleTier` | 9 | 0 | 108 | 0 | 108 |
| `Frelis.SPO.MiddleTier.Client` | 12 | 0 | 94 | 0 | 94 |
| `Frelis.SPO.Provider.PostgreSQL` | 5 | 0 | 28 | 0 | 28 |
| `Frelis.SPO.Provider.SQLite` | 9 | 8 | 30 | 0 | 38 |
| `Frelis.SPO.Provider.SqlServer` | 8 | 0 | 56 | 0 | 56 |
| `Frelis.SPO.Security` | 17 | 0 | 143 | 5 | 148 |
| `Frelis.SPO.Security.AspNetCore` | 2 | 0 | 7 | 0 | 7 |
| **Total** | **502** | **187** | **4,460** | **118** | **4,765** |

## Candidates for owner review

| Surface | Candidate and review evidence |
|---|---|
| `Frelis.SPO.Core.Sql.SqlIdentifier` | Consider an internal implementation once call sites in the provider packages and separately compiled consumers have a supported route. The current stability page already identifies it as a candidate. Preserve identifier validation at every SQL boundary during any move. |
| Constructors and assembly plumbing on `EntityMetadata` and `PropertyMetadata` | Consider editor-hiding generator-only construction and wiring. Generated modules still need access when compiled in provider or consumer assemblies. Keep the metadata application code uses for inspection discoverable. Verify any change with generated output compiled in a separate consumer. |
| `SpoReference<TTarget, TKey>` and the protected `SPOLiteObject` association hooks | Retain their existing editor hiding. The generator produces references to these symbols in application assemblies. Internal accessibility would require a coordinated generator and runtime design change. Test a separate consumer with references, collections, and unload/reload before considering narrower access. |
| `ISpoServerChangeSink`, `SpoServerChanges`, `SpoServerChangeEntry`, and `SpoDataLayerOptions.UseServerChangeSink` | Review whether these should remain discoverable as a supported extension point. The current path carries post-commit values into the remote assembly and exposes registration on the data layer. If the owner restricts this to framework integrations, verify consumer usage and the remote commit result contract before reducing visibility. |
| `SpoChangeSummary.Id` and `SpoConcurrencyException.Id` | Review deprecation in favor of their locked `Key` members. Keep compatibility for Guid callers through the D-64 process, and verify composite-key behavior in the same change. |
| `ISpoProvider`, `ISpoConnection`, `ISpoTransaction`, and the provider-neutral schema/query contracts | Decide which members the supported provider SPI needs. Confirm PostgreSQL, SQLite, SQL Server and independently compiled adapters can still implement the approved contract before any accessibility change. |

The locked generator behavior is the supported conversion of declared entities into module metadata and the module naming rule. The analyzer implementation types have their own inventory rows. The same distinction applies to stable unit-of-work behavior and the experimental replacement members identified on the stability page.

## Review after the merge train

Regenerate and compare the inventory at the train head. Review the API rows for localization and overrides, completion-related annotations and diagnostics, the authentication stack, and security context items as part of that comparison. Validate framework-generated code in a separate consumer, then verify the package layout and supported provider contracts. The owner records any promotions or changes under D-64 and checks the corresponding baseline, documentation, and acceptance evidence. Use the documented `[Obsolete]` procedure for a change to a locked member.
