# Development status

**In development: no stable release.** Development builds `0.1.0-alpha.N` are GitHub pre-releases, and the alpha API still changes from build to build. [Upgrading between versions](upgrading.md) says what each build asks of an application.

The tested subset runs on SQLite and PostgreSQL. An experimental [SQL Server](sql-server.md) provider ships since `0.1.0-alpha.6`, with [known limits](sql-server.md#known-limits). The packages are on the GitHub release page, not on NuGet; nothing is production-ready. See the [verified feature declarations](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/compatibility/features.json) for each feature's status. **Planned means unavailable:** features with `planned`, `specified`, `external-planned` or `unsupported` are unavailable. `Implemented`, `experimental`, `tested`, `provider-verified` and `release-ready` describe different stages of availability and verification. The `since` entry identifies the first tagged release, and features without it may exist only on main.

This documentation site does not imply a stable release, a NuGet package, a server or SDK, or a stable API.

Read the repository's [README](https://github.com/skvorc-dev/FrelisSPO#readme) and [tracked issues](https://github.com/skvorc-dev/FrelisSPO/issues) for current implementation progress.

When new features are implemented, verified examples and provider/version capability documentation will be published here along with release notes.

## What works today

On SQLite and PostgreSQL, from source: source-generated metadata, ObjectSpace create/read/update/delete and soft delete, transactions with rollback and uncertain-commit reporting, optimistic concurrency, a LINQ query subset (including joins, projections and scalar aggregates), associations, migrations, storage formats, column and table mapping, `CheckOnly`, and parameterized SQL with injection regression tests. Not yet: stored procedures, composite keys on writable entities (grouped views can have composite keys), and web endpoints (WebAPI, planned after `10.0.0-preview.1`). Each tested feature names its proving test classes in the manifest.

What each build added, all experimental:

| Build | New |
|---|---|
| `0.1.0-alpha.4.1` | [Inheritance mapping](inheritance.md), [complex value types](value-types.md), list helpers, [collations](text-comparison.md), batched writes |
| `0.1.0-alpha.4.2` | [Middle tier](middle-tier.md) |
| `0.1.0-alpha.5` | [Users, roles and rules](security.md), [audit trail](audit.md), [encrypted personal data](personal-data.md), [privacy requests](privacy-requests.md), [files and images](files.md), [views](views.md), [nested](nested.md) and [non-persistent](non-persistent.md) ObjectSpace; the middle tier carries files, audit reasons and permission snapshots |
| `0.1.0-alpha.6` | [Built-in sign-in](sign-in.md) with [second factors](authenticator.md) and [passkeys](passkeys.md), [SQL Server](sql-server.md) provider |
| `0.1.0-alpha.7` | [Templates](tooling.md), [scaffolding](existing-databases.md) from an existing database, [migration scripts](migrations.md) for administrators, wider [read auditing](audit.md), sign-in with built-in users in [ASP.NET Core](security.md), [trimming and Native AOT](aot.md), a contract for [providers](provider-guide.md) |
| `0.1.0-alpha.8` | [Existing tables with orphan references](existing-databases.md#associations-on-an-existing-schema), [packaged provider conformance tests](provider-guide.md#run-conformance-tests), and fixes to queries and value storage |

## Feature status values

Each feature and provider in the [capability manifest](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/compatibility/features.json) has one of these statuses, in this order. The manifest also uses `external-planned`, `unsupported` and `experimental`:

- `planned`: on the roadmap; no design or code yet.
- `specified`: designed in the architecture docs; not implemented.
- `implemented`: code exists; not yet proven by tests.
- `tested`: code exists and tests prove the behavior.
- `provider-verified`: tested against a real database provider.
- `release-ready`: verified and included in a release candidate.
