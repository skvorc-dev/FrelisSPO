# Benchmarks

**Experimental, one run each.** The SQLite numbers come from one run of commit `8a0236ce` (0.1.0-alpha.6) on 2026-12-19, the PostgreSQL numbers from one
run on 2026-12-26 ([below](#results-postgresql)). Your hardware, database and model will give other numbers. In each run every library executes the same
scenario against the same database.

- **Machine:** Intel Core i5-7500T (4 cores), Ubuntu 26.04.1 LTS, .NET 10.0.16, BenchmarkDotNet 0.15.8.
- **Raw reports of the SQLite run:** [`benchmarks/baseline/main-8a0236ce`](https://github.com/skvorc-dev/FrelisSPO/tree/main/benchmarks/baseline/main-8a0236ce).
- **The suite:** [`benchmarks/Frelis.SPO.Benchmarks`](https://github.com/skvorc-dev/FrelisSPO/tree/main/benchmarks/Frelis.SPO.Benchmarks)
  (scenarios and setup), with how to run it in [docs/benchmarks.md](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/benchmarks.md).
- **On every change:** the [benchmark gate](https://github.com/skvorc-dev/FrelisSPO/actions/workflows/benchmark-gate.yml) runs the five
  standard scenarios on a GitHub runner and puts the ratios into the job summary. It uses short runs, so its numbers are rougher than these.

## How each library is called

Every call starts fresh, as one request of an application would:

- **Frelis SPO:** a new ObjectSpace for each call, opened from the model.
- **EF Core:** a new `DbContext` for each call; reads use `AsNoTracking`. No context pooling and no compiled queries.
- **Dapper** and **hand-written ADO.NET:** a new connection for each call and SQL written by hand.

Connection pooling is on for all of them. Lower is better. Times are the Mean column of BenchmarkDotNet; the number in parentheses is the time against Frelis SPO (the library's mean divided by the mean of Frelis SPO).

## Results (SQLite)

| Scenario | Frelis SPO | Dapper | EF Core | Hand-written |
|---|---:|---:|---:|---:|
| Get one row by key | 16.8 µs | 25.0 µs (1.49) | 241.0 µs (14.35) | 18.5 µs (1.10) |
| Insert 1 row and commit | 332 µs | 218 µs (0.66) | 1,087 µs (3.27) | — |
| Insert 1,000 rows and commit | 13.0 ms | 7.6 ms (0.59) | 36.0 ms (2.77) | — |
| Load 100 rows, change them, commit | 2.62 ms | 1.83 ms (0.70) | 15.55 ms (5.94) | — |
| Query 100 rows with a filter | 273 µs | 296 µs (1.08) | 520 µs (1.90) | — |
| Project 100 rows to a DTO | 112 µs | 106 µs (0.95) | 332 µs (2.97) | — |

Memory allocated per call:

| Scenario | Frelis SPO | Dapper | EF Core | Hand-written |
|---|---:|---:|---:|---:|
| Get one row by key | 5.0 KB | 3.3 KB | 67.0 KB | 1.7 KB |
| Insert 1 row and commit | 8.2 KB | 5.1 KB | 76.2 KB | — |
| Insert 1,000 rows and commit | 2,219 KB | 2,697 KB | 12,029 KB | — |
| Load 100 rows, change them, commit | 173 KB | 205 KB | 991 KB | — |
| Query 100 rows with a filter | 66 KB | 52 KB | 139 KB | — |
| Project 100 rows to a DTO | 27 KB | 13 KB | 97 KB | — |

Frelis SPO is slower than Dapper at inserting (1 row and 1,000 rows), at loading and changing 100 rows, and at projecting 100 rows to a DTO,
and it allocates more than Dapper in the get-by-key, insert-1, filter and projection scenarios. Since the run of 2026-12-07 (0.1.0-alpha.5 and
earlier) the get by key went from 24.5 µs to 16.8 µs; the inserts, the update and the filter changed by less than the run-to-run noise or
slightly (insert of 1 row: 286 µs then, 332 µs now).

The 1,000-row insert varied widely between iterations (median 12.6 ms for Frelis SPO, standard deviation 5.9 ms), so its ratios are rough.
On SQLite the default batch size is 1, because a prepared row statement is faster there than a multi-row insert; batching is on by default
on PostgreSQL and SQL Server only (see [Speed](performance.md)), so these runs insert row by row.

## Results (PostgreSQL)

**Reads only, one run** of the [comparison suite](https://github.com/skvorc-dev/FrelisSPO/tree/main/benchmarks/comparison) on commit `50d0c57b`
(development version after 0.1.0-alpha.8) on 2026-12-26, on the same machine as above. PostgreSQL 18 runs on that machine too, so there is no network between them and the
library's own share of the time is larger than in most real installations. Every library reads the same table of 1,000 rows, which has an
index on category and amount. Each call opens a new session of the library (ObjectSpace, `DbContext`, connection) and connection pooling is on.
Frelis SPO tracks the objects it reads here; EF Core uses `AsNoTracking`.
No library prepares its statements automatically in this run. An application that gives Frelis SPO a connection string has this
[on by default](postgresql.md): in a separate short measurement on the same machine it took the page of 20 rows from 341 to 249 µs with Frelis SPO, and
from 269 to 201 µs with Dapper when switched on there too.

| Scenario | Frelis SPO | Dapper | EF Core | Hand-written |
|---|---:|---:|---:|---:|
| Get one row by key | 172 µs | 166 µs (0.96) | 390 µs (2.26) | 163 µs (0.95) |
| List of 100 rows | 385 µs | 290 µs (0.75) | 531 µs (1.38) | 273 µs (0.71) |
| Project 200 rows to a DTO | 448 µs | 400 µs (0.89) | 652 µs (1.45) | 369 µs (0.82) |
| Filter, sort, page of 20 rows | 364 µs | 270 µs (0.74) | 553 µs (1.52) | 262 µs (0.72) |

Memory allocated per call:

| Scenario | Frelis SPO | Dapper | EF Core | Hand-written |
|---|---:|---:|---:|---:|
| Get one row by key | 5.4 KB | 2.1 KB | 40.9 KB | 1.8 KB |
| List of 100 rows | 48.1 KB | 23.9 KB | 84.4 KB | 15.2 KB |
| Project 200 rows to a DTO | 39.3 KB | 31.1 KB | 101.2 KB | 21.4 KB |
| Filter, sort, page of 20 rows | 24.2 KB | 7.4 KB | 59.2 KB | 5.4 KB |

More libraries in the same run (time, and the ratio to Frelis SPO):

| Scenario | Frelis SPO | linq2db | NHibernate (stateless) | RepoDB | FreeSql | NPoco | SqlSugar |
|---|---:|---:|---:|---:|---:|---:|---:|
| Get one row by key | 172 µs | 249 µs (1.45) | 210 µs (1.22) | 177 µs (1.03) | 249 µs (1.44) | 244 µs (1.42) | 292 µs (1.69) |
| List of 100 rows | 385 µs | 333 µs (0.86) | 710 µs (1.84) | 326 µs (0.85) | 362 µs (0.94) | 371 µs (0.96) | 463 µs (1.20) |
| Project 200 rows to a DTO | 448 µs | 518 µs (1.16) | 586 µs (1.31) | 444 µs (0.99) | 774 µs (1.73) | 460 µs (1.03) | 643 µs (1.43) |
| Filter, sort, page of 20 rows | 364 µs | 452 µs (1.24) | 527 µs (1.45) | 287 µs (0.79) | 431 µs (1.18) | 350 µs (0.96) | 549 µs (1.51) |

Frelis SPO is close to Dapper at the single row and slower than Dapper at the list, the projection and the page; it is slower than
hand-written code in all four. Of the other libraries, linq2db, RepoDB, FreeSql and NPoco are faster at the list, RepoDB and NPoco at the page, and RepoDB is
level at the projection. Frelis SPO is faster than EF Core in all four scenarios and allocates more than Dapper in all of them.

The same run on 0.1.0-alpha.8 took 459 µs for the page and 493 µs for the projection. Since then a filter on PostgreSQL is sent in a form that can
use an index (see the [release notes](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/release-notes/0.1.0-alpha.9.md)); with 1,000 rows the
difference is small, and it grows with the table.

The full report, with the variants not shown here (long-lived sessions, read-only and tracked), is in
[`benchmarks/baseline/main-50d0c57b`](https://github.com/skvorc-dev/FrelisSPO/tree/main/benchmarks/baseline/main-50d0c57b). The rules of the comparison are in
[docs/benchmarks-method.md](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/benchmarks-method.md).

**Not shown yet:** writes on PostgreSQL, and SQL Server.

## Line-of-business get by key, three modes

A business entity read by key. In company mode every read is limited to the user's three companies. In secured mode it is limited to
one tenant and a row rule. EF Core (query filters), Dapper and the hand-written code (the same conditions in SQL) apply the same
restriction, and the run checks that all four return the same row.

| Mode | Frelis SPO | Dapper | EF Core | Hand-written |
|---|---:|---:|---:|---:|
| Plain | 16.9 µs | 31.5 µs (1.86) | 241.3 µs (14.25) | 18.3 µs (1.08) |
| Company | 33.9 µs | 41.9 µs (1.23) | 309.1 µs (9.11) | 30.3 µs (0.89) |
| Secured | 31.9 µs | 35.3 µs (1.11) | 250.8 µs (7.86) | 23.1 µs (0.72) |

Allocations: Plain 5.0 KB (Frelis SPO), 6.4 KB (Dapper), 66.6 KB (EF Core), 1.7 KB (hand-written); Company 10.0, 6.5, 78.6 and 2.6 KB;
Secured 11.4, 6.3, 67.1 and 2.1 KB. In company and secured mode Frelis SPO allocates more than Dapper and the hand-written code.

The report of this scenario also holds rows for Frelis SPO alone on PostgreSQL and SQL Server. No other library ran on them, so they say
nothing about a comparison and are not used here. They were also measured with connection pooling off (a setting of the test
server's test suite), so each PostgreSQL call there pays for a new physical connection, about 11 ms; they are not a speed figure.

## Run it yourself

```bash
dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release -- \
  --filter '*InsertBenchmarks*' '*GetByKeyBenchmarks*' '*UpdateBenchmarks*' '*QueryFilterBenchmarks*' '*ProjectionBenchmarks*' '*LobGetByKeyBenchmarks*'
```

The PostgreSQL reads, with a connection string to an empty test database of your own:

```bash
export FRANKENSPO_PG_COMPARISON="Host=...;Database=...;Username=...;Password=..."
dotnet run --project benchmarks/comparison/Frelis.SPO.Benchmarks.Comparison -c Release -- --full --provider postgresql --filter '*'
```

If a scenario looks unfair to one of the libraries, please open an [issue](https://github.com/skvorc-dev/FrelisSPO/issues): we will
fix the scenario, not the numbers.
