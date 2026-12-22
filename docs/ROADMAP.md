# Development roadmap

No calendar release dates are committed. Work is ordered by verified gates.

Frelis SPO has one entity model on a base class, setters that notice changes, lifecycle hooks, an ObjectSpace with events,
sync and async calls, and built-in audit, files and personal-data support. A row marked planned is **not available**; the
[feature manifest](compatibility/features.json) says what is tested today.

**Goal:** a full ORM on .NET 10 LTS and newer only; feature parity with EF Core and other full ORMs first, then the gaps to any other ORM, never at the cost of speed or security.

**Version numbers follow .NET LTS:** the packages' major version is the .NET LTS they target. The first NuGet
package is `10.0.0-preview.1` and the first production release `10.0.0`, both on .NET 10 LTS; 10.x gets fixes and
security updates as long as .NET 10 is supported (until November 2028). The next major is 12.x on .NET 12 LTS; while both
are supported, changes that run on both go into both, and changes that need .NET 12 go into 12.x only. Work on 12.x starts on the .NET 12 previews after 10.0.0, so 12.0.0 can ship with .NET 12. Breaking
changes come only with a new major; minor versions add features.

| Release | What it adds | Gate | State |
|---|---|---|---|
| Done | Foundation, SQLite and PostgreSQL proofs of concept, first development builds up to `0.1.0-alpha.1` | Tests on both providers | Done (2026-11-06) |
| `0.1.0-alpha.2` | One entity model on `SPOBaseObject`, persistent properties with generated setters and changes noticed in the setter, generated typed row readers and writers, soft delete and versioning switches, lifecycle hooks with property changing notification, ObjectSpace events and API with sync and async calls and cancellation and read-only queries, ID build checks, EF Core speed gate in CI, speed quick wins, cheap schema change detection at open with an opt-in PostgreSQL schema change counter and its SQL script | Conformance tests on SQLite and PostgreSQL | Released 2026-11-14 as a GitHub pre-release. [Release notes](release-notes/0.1.0-alpha.2.md) |
| `0.1.0-alpha.3` | Associations with batched lazy loading, transactions and row locks, gap-free numbers, data layer from configuration, security seams, tenant/company mode and global query filters, server-set values returned after commit, a statement cache for get-by-key, declared indexes and string max length, bulk update and delete and raw SQL, experimental | Conformance tests on SQLite, PostgreSQL and SQL Server, injection cases for every SQL-producing feature | Released 2026-11-20 as a GitHub pre-release. [Release notes](release-notes/0.1.0-alpha.3.md) |
| `0.1.0-alpha.4.1` | Inheritance mapping, complex value types, list helpers, collations, batched inserts, updates and deletes, provider speed work; first of two parts of alpha.4 | Conformance tests on SQLite, PostgreSQL and SQL Server, injection cases for every SQL-producing feature | Released 2026-11-23 as a GitHub pre-release. [Release notes](release-notes/0.1.0-alpha.4.1.md) |
| `0.1.0-alpha.4.2` | Middle tier core: a remote ObjectSpace over HTTP and JSON with the application's own authentication | Conformance tests on all three providers; the isolation matrix over the wire | Released 2026-11-25 as a GitHub pre-release. [Release notes](release-notes/0.1.0-alpha.4.2.md) |
| `0.1.0-alpha.5` | Own-use build: experimental users and roles, audit trail with levels, nested ObjectSpace and non-persistent objects, delayed properties, compliance helpers, speed work with batched writes; then files and images and personal-data and privacy fields; moving from an existing database moved to later | Conformance tests on all three providers; the owner's own application runs on it | Release prepared as a GitHub pre-release; tag follows. [Release notes](release-notes/0.1.0-alpha.5.md) |
| `0.1.0-alpha.6` | Experimental SQL Server provider package, experimental built-in password, external, authenticator, recovery-code and passkey sign-in, user administration, security audit findings and the alpha.5.1 fixes | Full local acceptance and the live provider release gate | Released 2026-12-18 as a GitHub pre-release. [Release notes](release-notes/0.1.0-alpha.6.md) |
| `0.1.0-alpha.7` | Exact number comparisons, complete read auditing with company and class visibility, project templates, scaffolding from an existing database, migration scripts for administrators, ASP.NET Core sign-in with built-in users, provider contract, local tool server | Full local acceptance and the live provider release gate | Release prepared as a GitHub pre-release; tag follows. [Release notes](release-notes/0.1.0-alpha.7.md) |
| `10.0.0-preview.1` | Analyzer messages with the exact fix; nested ObjectSpace and non-persistent objects, views, audit trail with levels, compliance helpers, speed work, opt-in users, roles and login, ID registry and IDE fixes, migration script for administrators, bulk update and delete, SQL Server provider, logging, diagnostics and OpenTelemetry with connection resilience, raw SQL writes, published comparison benchmarks, release readiness | All of the above stable; a real application runs on it; every "settling" API locked or changed | Planned |
| `10.0.0` | Stabilization of everything in preview.1; no new features | A real application in production use; API stable | Planned |
| Later | moving from an existing database and scaffolding entities from it; our own SQLite driver `Frelis.Data.SQLite` as a separate package (in `10.0.0` if there is time, else 10.x), then our own drivers for PostgreSQL, MySQL and MariaDB and others after `10.0.0`, one at a time; providers after `10.0.0`: MySQL / MariaDB in 10.1, Oracle in 10.2, IBM Db2 in 10.3; data seeding, stored procedures and query tags in 10.1, an optional outbox package, full-text search and per-property value converters in 10.1, a change feed and translatable data fields in 10.2, Firebird in 10.4 (proposed), JSON columns, composite keys for existing databases, a caching data layer on real need, the later backlog (stored procedures, full-text, vectors, AOT on mobile and WASM, …) | Separate readiness checks | Planned |

The remote ObjectSpace
is built in this repository for `0.1.0-alpha.4.2`; the web endpoint (OData, GraphQL) follows after `10.0.0-preview.1`. Samples and documentation
are part of every release, not post-release chores.
