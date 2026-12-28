# Speed: caching, batching and measured numbers

<!-- spo-feature: query_cache, batched_inserts, batched_updates_deletes -->
Available since `0.1.0-alpha.3`. Current pre-release: `0.1.0-alpha.10`.

**Experimental.** The measured numbers, against EF Core, Dapper and hand-written ADO.NET, are on [Benchmarks](benchmarks.md). This page
explains what makes the calls fast and what is not done yet.

## What is cached, and why a hit cannot be wrong

Each data layer keeps one statement cache (`StatementCacheSize`, 1 024 shapes per partition; 0 switches it off).

- **Get by key** of an entity read through its generated row code: the SQL text, in tenant and company mode too. Since `0.1.0-alpha.7`: a typed keyed read returns the materialized row directly from the provider, with the key kept in its typed identity-map form.
- **Entity queries and `FindObject`:** eligible filters and sorts reuse their translation and SQL text. Simple filters, sorts, saved filters and `FindObject` are available in alpha.6. Since `0.1.0-alpha.7`, coverage extends to reference paths, `Include` and `ThenInclude` loads, `ToPage` with a count, and server-mode pages. Each execution binds its own filter, scope, keys and page size. Keyset pages reuse their SQL text across cursor values.

Since `0.1.0-alpha.7`: a middle-tier get by key can reuse the typed statement on the server for an ordinary entity in a fresh request space. Reads that include deleted rows, views, hierarchies and boxed rows keep the general keyed query. The server and client also reuse temporary HTTP body buffers, and cached sessions and permission snapshots compare the token digest and ordered company IDs without formatting strings.

The key of an entry is a **shape**, never a value: the operation, the entity, the modes, the lengths of lists, the form of the filter. It is
compared in full on a hit (a hash only picks the bucket), and the tenant, the companies, the keys and the values of a filter are parameters
of every call, never part of a cached text. A shape that cannot be keyed completely is translated and rendered as without a cache, and
counted as uncacheable; it is never cached under a coarser key. The test suites run in a verify mode that renders every hit a second time
and fails on any difference.

- **Projections, groups and cursor pages:** a mapped-column selector reuses its plan and SQL template. Eligible integer projection operands
  and grouped filter values bind on each call. A compound closed arithmetic operand such as `settings.Offset + 1` is bound once by ordinary translation instead of being walked by the cache scan, so a captured property getter runs once per execution. Cursor pages reuse the definition's translation and check signed cursors against the
  fingerprint of the current scoped query. Grouped and computed projection statements still render their SQL on each call.

Explicit joins, standalone aggregates, and projection or grouping shapes outside the supported subset take the ordinary translation
path. A get by key behind a query filter renders its statement on each call. Filters that read context values or query a searchable
protected field also take ordinary binding. Bare `Query<T>().ToList()` has no translation to cache.

PostgreSQL also prepares repeated statements on the server (see [PostgreSQL](postgresql.md#automatic-statement-preparation)).

## Batching

With `BatchSize` above 1 (the default is 100 on PostgreSQL and SQL Server, 1 on SQLite, where a prepared row statement is faster) a commit
sends new rows in multi-row inserts, and on PostgreSQL and SQL Server consecutive updates and deletes in one command. A batch that fails with
an error about a row is rolled back to a savepoint and written again row by row, so the error names the row; if every row then succeeds, the
commit fails closed (`SPO1290`) and nothing is saved. What is and is not batched: [Data layers](data-layers.md#batched-inserts).

Source: `GetByKeyCacheTests`, `SimpleQueryCacheTests`, `ProjectionCacheTests`, `RenderCacheTests`, `StatementCacheLayerTests`,
`BatchedInsertTests`, `BatchFailureTests`, `BatchFaultTests`, `SecuredBatchTests`.
