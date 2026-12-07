# Caching and speed

**Status: specified** for the 10.0 target. Available today: generated typed row readers and writers, prepared command
reuse during a save, the schema check once per database, and the EF Core speed gate workflow (advisory; CI is paused).
The statement and query cache, batched writes, the read-only fast path and the published comparison are planned.

Sources: D-96, D-105 (7), D-107, D-108, D-115, D-122, D-133, D-134, D-139, step files
P1-F2, P1-F6a, P1-F6b,
P1-F6, P1-F13. Measured numbers are in
[benchmarks](../benchmarks.md); this page states only the design.

## Policy (D-96)

- FrankenSPO aims to be significantly faster than EF Core. Dapper is a direction, not a target.
- Public speed claims quote measured numbers only, with hardware and versions.
- No optimisation loops chasing one number. A speed card stops at its acceptance.
- Speed is never bought with a weaker rule: every cache and fast path keeps the same SQL text, results, tracking
  state and exceptions.

## What is fast by construction — Available

- **No reflection and no boxing on the row path** (D-107). Rows are read and parameters written by generated, typed
  code per class. Each class reads and writes its own slots after calling its base, so classes can live in different
  assemblies. Providers implement `ISpoRowReader` and `ISpoRowWriter`.
- **Changes noticed in the setter** (D-106): a save knows the changed columns without comparing snapshots, and an
  unchanged loaded object allocates nothing extra ([tracking](tracking.md)).
- **Only changed columns are written.**
- **Quick wins of step F6a** (D-115): one prepared command per table and changed-column set during a save, lighter
  save bookkeeping, allocation-free single-column keys, projections read straight from the typed reader, old-value
  storage sized to the entity.
- **Schema check once at start** (D-122): the full check runs once per model, database and mode. Checking at every
  open is an explicit opt-in.
- **Classes without hooks cost nothing** in the commit: the generated hook mask lets it skip them (built with step F4).

## The speed gate — Available as a workflow (D-108)

A benchmark entity that maps the same table and columns in EF Core and FrankenSPO; the gate compares medians per
standard scenario and fails only when FrankenSPO is more than 5 % slower, after one rerun. All ratios go to the job
summary; Dapper is reported and never gated. It becomes a required check only after two weeks without a false
failure. CI is paused at present, so the gate runs locally.

## Statement and query cache — Planned (steps F6b and F6, D-133)

Automatic, bounded and kept per data layer.

| Rule | Why |
|---|---|
| The key is the full shape and is compared in full on a hit; the hash only picks the bucket | A wrong hit would return another query's rows |
| Every value the translator evaluates for anything but a parameter is part of the key; otherwise the shape is not cached | Value-dependent SQL text must never be reused |
| Value checks run on every hit | Rules such as "UTC only" still apply |
| Tenant and company values are parameters, never part of a cached text | Isolation cannot be cached away |
| A test-only verify mode renders cold on each hit in the conformance suites | The cache is proven equal to no cache |
| Golden SQL is identical with the cache on and off | No behaviour change |

- **Step F6b** (after `0.1.0-alpha.3`): the cache core, the get-by-key fast path, and simple filters on one entity
  (`Where`, optional `OrderBy`, `Skip`, `Take`); `FindObject` uses the same cache.
- **Step F6:** every statement kind and every LINQ shape, list parameters (typed arrays on PostgreSQL, padded buckets
  on SQLite), prepared commands and command reuse, counters for caches and batches.

## Batched writes — Planned (step F6, D-133)

Inserts, updates and deletes are batched by default. A failure still names the exact row. A batch that fails but
would succeed row by row fails the commit.

## Read paths — Planned

- **Get-by-key** within 2× of hand-written data access, with a new ObjectSpace per call (step F6, D-105 (7), D-144).
- **`GetMany`** for a list of keys, with allocation budgets (step F6).
- **Read-only fast path** for `.ReadOnly()` queries (step F6; the API comes in step F5, see [query](query.md)).

## An own SQLite access layer — only by measurement (D-134)

A time-boxed spike in step F6. It is built only if it shows at least a 25 % median gain and passes the SQLite and
conformance suites; otherwise nothing is merged.

## Benchmarks and published comparisons — Planned (steps F6 and F13, D-139)

- A standard benchmark suite on SQLite and PostgreSQL with a hand-written ADO.NET baseline, in both lifecycles (a new
  ObjectSpace per call, and a long-lived one). PostgreSQL is report-only in CI and gated on the project's own runner.
- A public, reproducible comparison with open-source libraries only (EF Core, Dapper, linq2db, NHibernate, FreeSql,
  SqlSugar, RepoDB, NPoco, plus the ADO.NET baseline), with fairness rules, pinned versions and dated results. It
  lives in its own solution outside `FrankenSPO.slnx`, so the product's dependency list never sees the other
  libraries.
- A public feature comparison table with a source link per cell.
- Products whose licences do not allow publishing results are never part of the repository.

## Not offered

A second-level (shared) object cache or caching data layer before a real need (D-118 (10)); compiled-query APIs the
developer must call by hand (the cache is automatic); runtime IL emission on the default path (D-101).
