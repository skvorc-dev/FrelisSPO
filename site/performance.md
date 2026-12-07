# Speed: caching, batching and measured numbers

<!-- spo-feature: query_cache, batched_inserts, batched_updates_deletes -->
Since `0.1.0-alpha.3`

**Experimental.** The measured numbers, against EF Core, Dapper and hand-written ADO.NET, are on [Benchmarks](benchmarks.md). This page
explains what makes the calls fast and what is not done yet.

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
