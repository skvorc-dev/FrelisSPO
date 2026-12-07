# Release readiness

**Status: specified** for the 10.0 target. Available today: development builds `0.1.0-alpha.N` as GitHub
pre-releases, the feature manifest, the API stability list, the public-API analyzer files, locked package versions and
the supply-chain guards. Everything that step F24 adds is planned.

What must be true before `10.0.0-preview.1` and `10.0.0`. Sources: D-13, D-23, D-54, D-64, D-69, D-98, D-104, D-116,
D-140, step file P1-F24, [roadmap](../ROADMAP.md),
[API stability](../api-stability.md), [release checklist](../RELEASE_CHECKLIST.md).

## Versions and support (D-116)

- The major version is the .NET LTS the packages target: 10.x on .NET 10, 12.x on .NET 12. Non-LTS .NET versions get
  no major of their own.
- A major gets fixes and security updates until its .NET LTS leaves support.
- Breaking changes come only with a new major. Minor versions add features.
- Development builds stay `0.1.0-alpha.N` and are published on GitHub only. The first NuGet package is
  `10.0.0-preview.1`.

## Release line

| Release | Follows | Holds |
|---|---|---|
| `0.1.0-alpha.2` | step F5 | Base classes, setters, typed readers and writers, hooks, the ObjectSpace API |
| `0.1.0-alpha.3` | step F11 | Associations, transactions and locks, numbers, data layers, seams and tenancy, commit result |
| `0.1.0-alpha.4.1` | step F18 | Query cache, inheritance, value types, existing databases, raw SQL reads, files, protected fields, list helpers |
| `10.0.0-preview.1` | step F24 | Every step on the board, SQL Server included, stable; a real application runs on it |
| `10.0.0` | — | A real application in production use; the API stable |

## Capability truth — Available (D-13)

Feature status lives only in [features.json](../compatibility/features.json) and moves only with test evidence. The
repository validation checks that every `tested` feature names test classes that exist.

## API stability — Available (D-64)

Every public API is locked, settling or experimental, listed in [API stability](../api-stability.md); the public-API
analyzers enforce the list. On the `0.1.0-alpha` line a step that replaces a locked API removes the old one and the
release notes list it (the one-time break, D-98).

## Step F24 — Planned (D-140)

No new features. A card of this step changes behaviour only to fix a defect it found.

| Card | Outcome |
|---|---|
| P1.F24.1 API lock | Every public API is locked or marked experimental. The one-time break ends: from `10.0.0-preview.1` a removal or change needs `[Obsolete]` for one published version first |
| P1.F24.2 Provider contract | Frozen and documented, with a guide for provider authors ([providers](providers.md)) |
| P1.F24.3 Conformance suite | Published as a package others can run against their own provider (D-95) |
| P1.F24.4 Packaging | Package metadata, validation, reproducible builds, language packages for the translated resources |
| P1.F24.6 CI | Runs again on Linux, Windows and macOS |
| P1.F24.7 Trimming and Native AOT | A trimmed and an AOT-published sample run as smoke tests |
| P1.F24.5 Release workflow | Sign, attest and publish on the owner's approval (D-104). Nothing is published by a card |
| P1.F24.8 Docs and version | Docs and the feature manifest describe exactly what ships: what is tested, on which providers and operating systems; upgrade notes |

## Supply chain — Available (D-102, D-104)

Package versions are set in one place; every project commits a lock file and restores in locked mode; packages come
from one source; workflow actions are pinned by commit hash. A known-vulnerable package fails the build. Signed and
attested packages come with the first NuGet release (Planned, step F24).

## Platforms

Tested today on Linux (CI on Windows and macOS returns in step F24). Trimming and Native AOT are smoke-tested in step
F24; AOT on mobile and in the browser is later backlog (D-99).

## Not part of 10.0.0

See "After 10.0.0" on the [overview](OVERVIEW.md).
