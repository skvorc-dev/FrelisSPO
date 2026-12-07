# Speed: caching, batching and measured numbers

<!-- spo-feature: query_cache, batched_inserts, batched_updates_deletes -->
Since `0.1.0-alpha.3`

**Experimental.** Every number on this page comes from the committed baseline
[`benchmarks/baseline/main-3399edc.md`](https://github.com/skvorc-dev/FrelisSPO/blob/main/benchmarks/baseline/main-3399edc.md):
one nightly run of commit `3399edc7` on an Intel Core i5-7500T (4 cores), .NET 10.0.14. The commit is older than the newest code, one run is
not an average, and your hardware, database and model give other numbers.

## Get by key against hand-written data access

The goal is at most 2.0 times the time of hand-written data access, with a new ObjectSpace for each call.

| Suite and mode (SQLite) | FrankenSPO | Hand-written | Ratio |
|---|---:|---:|---:|
| Line-of-business, plain | 11.66 µs | 16.99 µs | 0.69 |
| Line-of-business, company mode | 26.54 µs | 27.29 µs | 0.97 |
| Line-of-business, secured | 24.87 µs | 20.66 µs | 1.20 |
| Standard get-by-key scenario | 59.28 µs | 16.50 µs | **3.59 (above the goal)** |

The standard get-by-key scenario is above the goal. It allocated 13.23 KB per call (hand-written: 1.62 KB); the line-of-business plain case
allocated 4.84 KB (hand-written: 1.62 KB).

On PostgreSQL the line-of-business get by key measured 11.07 ms (plain), 11.24 ms (company) and 11.10 ms (secured), with 45.98 to 53.06 KB
per call; no hand-written PostgreSQL case ran, so there is no ratio.

## Other measured scenarios (SQLite)

| Scenario | Mean | Allocated |
|---|---:|---:|
| Insert 1 row and commit | 408.9 µs | 17.94 KB |
| Insert 1000 rows and commit (median 6.90 ms; this case varied widely) | 9.42 ms | 2228.81 KB |
| Load and update 100 rows | 2.453 ms | 182.81 KB |
| Query 100 rows with a filter | 329.2 µs | 73.86 KB |
| Project 100 rows to a DTO | 163.5 µs | 35.42 KB |

Through the middle tier (client, in-process server, SQLite) a get by key measured 445.32 µs against 18.22 µs locally, and a commit of 100
objects 4.265 ms against 1.237 ms: the wire costs more than a local database call does.

## What is cached, and why a hit cannot be wrong

Each data layer keeps one statement cache (`StatementCacheSize`, 1 024 shapes per partition; 0 switches it off).

- **Get by key** of an entity read through its generated row code: the SQL text, in tenant and company mode too.
- **Queries with simple filters and sorts, `FindObject` and saved filters:** the translation of the expression, and the SQL text it renders to.
  Keyset pages reuse their SQL text across cursor values.

The key of an entry is a **shape**, never a value: the operation, the entity, the modes, the lengths of lists, the form of the filter. It is
compared in full on a hit (a hash only picks the bucket), and the tenant, the companies, the keys and the values of a filter are parameters
of every call, never part of a cached text. A shape that cannot be keyed completely is translated and rendered as without a cache, and
counted as uncacheable; it is never cached under a coarser key. The test suites run in a verify mode that renders every hit a second time
and fails on any difference.

**Not cached:** queries with a projection, an include, a group, a join or an aggregate are translated and rendered every time (the compiled
reader of a projection shape is kept, so it is compiled once); a get by key behind a query filter renders its statement every time; a bare
`Query<T>().ToList()` has nothing to translate.

PostgreSQL also prepares repeated statements on the server (see [PostgreSQL](postgresql.md#automatic-statement-preparation)).

## Batching

With `BatchSize` above 1 (the default is 100 on PostgreSQL and SQL Server, 1 on SQLite, where a prepared row statement is faster) a commit
sends new rows in multi-row inserts, and on PostgreSQL and SQL Server consecutive updates and deletes in one command. A batch that fails with
an error about a row is rolled back to a savepoint and written again row by row, so the error names the row; if every row then succeeds, the
commit fails closed (`SPO1290`) and nothing is saved. What is and is not batched: [Data layers](data-layers.md#batched-inserts).

Source: `GetByKeyCacheTests`, `SimpleQueryCacheTests`, `ProjectionCacheTests`, `RenderCacheTests`, `StatementCacheLayerTests`,
`BatchedInsertTests`, `BatchFailureTests`, `BatchFaultTests`, `SecuredBatchTests`.
