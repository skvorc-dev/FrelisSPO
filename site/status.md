# Development status

**In development: no stable release.** Development builds `0.1.0-alpha.N` are GitHub pre-releases (D-69); Frelis SPO is being reshaped (D-72, decisions D-74 to D-99), so the current alpha API changes step by step.

**No stable release yet:** the tested subset runs on SQLite and PostgreSQL (CRUD through an ObjectSpace with soft delete, a LINQ query subset, associations, migrations). A [SQL Server](sql-server.md) provider is being built and is not available yet. There is no production-ready or published package. See the [verified feature declarations](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/compatibility/features.json) for each feature's status. **Planned means unavailable:** anything not marked `tested` or `implemented` there is not available.

This documentation site does not imply a released package, server, SDK or usable API.

Read the repository's [README](https://github.com/skvorc-dev/FrelisSPO#readme) and [tracked issues](https://github.com/skvorc-dev/FrelisSPO/issues) for current implementation progress.

When new features are implemented, verified examples and provider/version capability documentation will be published here along with release notes.

## What works today

On SQLite and PostgreSQL, from source: source-generated metadata, ObjectSpace add/get/update/delete and soft delete, transactions with rollback and uncertain-commit reporting, optimistic concurrency, a LINQ query subset (including projections and scalar aggregates), storage formats, column and table mapping, `CheckOnly`, and parameterized SQL with injection regression tests. Not yet: views, stored procedures, associations, audit of who changed what, joins, composite keys, MiddleTier and WebApi. Each tested feature names its proving test classes in the manifest.

In `0.1.0-alpha.4.1`: [inheritance mapping](inheritance.md), [complex value types](value-types.md), list helpers, [collations](text-comparison.md) and batched writes, all experimental. In `0.1.0-alpha.4.2`: the [middle tier](middle-tier.md), experimental.

## Feature status values

Each feature and provider in the [capability manifest](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/compatibility/features.json) has one of these statuses, in this order. The manifest also uses `external-planned`, `unsupported` and `experimental`:

- `planned`: on the roadmap; no design or code yet.
- `specified`: designed in the architecture docs; not implemented.
- `implemented`: code exists; not yet proven by tests.
- `tested`: code exists and tests prove the behavior.
- `provider-verified`: tested against a real database provider.
- `release-ready`: verified and included in a release candidate.
