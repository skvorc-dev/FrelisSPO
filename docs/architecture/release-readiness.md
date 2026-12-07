# Release readiness

**Status: specified** for the 10.0 target. Available today: development builds `0.1.0-alpha.N` as GitHub
pre-releases, the feature manifest, the API stability list, the public-API analyzer files, locked package versions and
the supply-chain guards. Everything the release step adds is planned.

What must be true before `10.0.0-preview.1` and `10.0.0`. See also: [roadmap](../ROADMAP.md), [API stability](../api-stability.md), [release checklist](../RELEASE_CHECKLIST.md).

## Versions and support

- The major version is the .NET LTS the packages target: 10.x on .NET 10, 12.x on .NET 12. Non-LTS .NET versions get
  no major of their own.
- A major gets fixes and security updates until its .NET LTS leaves support.
- Breaking changes come only with a new major. Minor versions add features.
- Development builds stay `0.1.0-alpha.N` and are published on GitHub only. The first NuGet package is
  `10.0.0-preview.1`.

## Release line

| Release | Follows | Holds |
|---|---|---|
| `0.1.0-alpha.2` | the ObjectSpace API | Base classes, setters, typed readers and writers, hooks, the ObjectSpace API |
| `0.1.0-alpha.3` | the commit result | Associations, transactions and locks, numbers, data layers, seams and tenancy, commit result |
| `0.1.0-alpha.4.1` | the list helpers | Query cache, inheritance, value types, existing databases, raw SQL reads, files, protected fields, list helpers |
| `10.0.0-preview.1` | the release step | Every step on the board, SQL Server included, stable; a real application runs on it |
| `10.0.0` | — | A real application in production use; the API stable |

## Capability truth — Available

Feature status lives only in [features.json](../compatibility/features.json) and moves only with test evidence. The
repository validation checks that every `tested` feature names test classes that exist.

## API stability — Available

Every public API is locked, settling or experimental, listed in [API stability](../api-stability.md); the public-API
analyzers enforce the list. On the `0.1.0-alpha` line a step that replaces a locked API removes the old one and the
release notes list it (the one-time break).

## The release step — Planned

No new features. This step changes behaviour only to fix a defect it found.

| Work | Outcome |
|---|---|
| API lock | Every public API is locked or marked experimental. The one-time break ends: from `10.0.0-preview.1` a removal or change needs `[Obsolete]` for one published version first |
| Provider contract | Frozen and documented, with a guide for provider authors ([providers](providers.md)) |
| Conformance suite | Published as a package others can run against their own provider |
| Packaging | Package metadata, validation, reproducible builds, language packages for the translated resources |
| CI | Runs again on Linux, Windows and macOS |
| Trimming and Native AOT | A trimmed and an AOT-published sample run as smoke tests |
| Release workflow | Sign, attest and publish on the owner's approval. Nothing is published without it |
| Docs and version | Docs and the feature manifest describe exactly what ships: what is tested, on which providers and operating systems; upgrade notes |

## Supply chain — Available

Package versions are set in one place; every project commits a lock file and restores in locked mode; packages come
from one source; workflow actions are pinned by commit hash. A known-vulnerable package fails the build. Signed and
attested packages come with the first NuGet release (Planned).

## Platforms

Tested today on Linux (CI on Windows and macOS comes with the release step, which also smoke-tests
trimming and Native AOT); AOT on mobile and in the browser is later backlog.

## Not part of 10.0.0

See "After 10.0.0" on the [overview](OVERVIEW.md).
