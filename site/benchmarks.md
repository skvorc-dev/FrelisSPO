# Benchmarks

**Experimental, one run each.** All numbers come from commit `735fde8f` (0.1.0-alpha.11), measured on 2027-01-02. Your hardware, database and model will give other numbers. In each run every library executes the same
scenario against the same database.

- **Machine:** Intel Core i5-7500T (4 cores), Ubuntu 26.04.1 LTS, .NET 10.0.16, BenchmarkDotNet 0.15.8.
- **Raw reports:** [`benchmarks/baseline/main-735fde8f`](https://github.com/skvorc-dev/FrelisSPO/tree/main/benchmarks/baseline/main-735fde8f).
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
| Get one row by key | 16.3 µs | 23.8 µs (1.46) | 221.2 µs (13.56) | 17.5 µs (1.07) |
| Insert 1 row and commit | 221 µs | 155 µs (0.70) | 843 µs (3.82) | — |
| Insert 1,000 rows and commit | 6.2 ms | 6.4 ms (1.03) | 31.8 ms (5.14) | — |
| Load 100 rows, change them, commit | 2.84 ms | 1.71 ms (0.60) | 4.78 ms (1.69) | — |
| Query 100 rows with a filter | 258 µs | 278 µs (1.08) | 484 µs (1.88) | — |
| Project 100 rows to a DTO | 105 µs | 101 µs (0.96) | 305 µs (2.91) | — |

Memory allocated per call:

| Scenario | Frelis SPO | Dapper | EF Core | Hand-written |
|---|---:|---:|---:|---:|
| Get one row by key | 4.9 KB | 3.3 KB | 66.9 KB | 1.7 KB |
| Insert 1 row and commit | 8.2 KB | 5.1 KB | 76.2 KB | — |
| Insert 1,000 rows and commit | 2,219 KB | 2,697 KB | 12,029 KB | — |
| Load 100 rows, change them, commit | 173 KB | 205 KB | 942 KB | — |
| Query 100 rows with a filter | 66 KB | 52 KB | 139 KB | — |
| Project 100 rows to a DTO | 26 KB | 13 KB | 97 KB | — |

Frelis SPO is slower than Dapper at inserting one row, at loading and changing 100 rows, and slightly at projecting 100 rows to a DTO. It is level with
Dapper at inserting 1,000 rows. It allocates more than Dapper in the get-by-key, insert-1, filter and projection scenarios.

**Inserts and updates are measured after a long warm-up.** Each measurement of these scenarios is a single call, and .NET compiles code to its fast form only
after many calls. With the default warm-up, the run of the same morning measured the 1,000-row insert before that point: 18.8 ms with Frelis SPO,
6.7 ms with Dapper, 32.4 ms with EF Core. So these scenarios ran again with 150 warm-up calls and 50 measured calls for every library, and the
tables show that run. An application that has just started is nearer to the first numbers. Both reports are in the folder above; the
second one is in the files ending in `-warm`. Earlier versions of this page used the default warm-up, so their insert and update times cannot be compared with these.

On SQLite the default batch size is 1, because a prepared row statement is faster there than a multi-row insert; batching is on by default
on PostgreSQL and SQL Server only (see [Speed](performance.md)), so these runs insert row by row.

## Results (PostgreSQL)

**Reads only, one run** of the [comparison suite](https://github.com/skvorc-dev/FrelisSPO/tree/main/benchmarks/comparison) on commit `735fde8f`
(0.1.0-alpha.11) on 2027-01-02, on the same machine as above. PostgreSQL 18 runs on that machine too, so there is no network between them and the
library's own share of the time is larger than in most real installations. Every library reads the same table of 1,000 rows, which has an
index on category and amount. Each call opens a new session of the library (ObjectSpace, `DbContext`, connection) and connection pooling is on.
Frelis SPO tracks the objects it reads here; EF Core uses `AsNoTracking`.

| Scenario | Frelis SPO | Dapper | EF Core | Hand-written |
|---|---:|---:|---:|---:|
| Get one row by key | 176 µs | 167 µs (0.95) | 375 µs (2.14) | 164 µs (0.93) |
| List of 100 rows | 418 µs | 275 µs (0.66) | 522 µs (1.25) | 260 µs (0.62) |
| Project 200 rows to a DTO | 429 µs | 426 µs (0.99) | 638 µs (1.49) | 353 µs (0.82) |
| Filter, sort, page of 20 rows | 360 µs | 264 µs (0.73) | 556 µs (1.54) | 249 µs (0.69) |

Memory allocated per call:

| Scenario | Frelis SPO | Dapper | EF Core | Hand-written |
|---|---:|---:|---:|---:|
| Get one row by key | 7.2 KB | 2.1 KB | 40.9 KB | 1.8 KB |
| List of 100 rows | 63.6 KB | 23.9 KB | 84.4 KB | 15.2 KB |
| Project 200 rows to a DTO | 39.3 KB | 31.1 KB | 101.2 KB | 21.4 KB |
| Filter, sort, page of 20 rows | 27.4 KB | 7.4 KB | 59.2 KB | 5.4 KB |

More libraries in the same run (time, and the ratio to Frelis SPO):

| Scenario | Frelis SPO | linq2db | NHibernate (stateless) | RepoDB | FreeSql | NPoco | SqlSugar |
|---|---:|---:|---:|---:|---:|---:|---:|
| Get one row by key | 176 µs | 244 µs (1.39) | 202 µs (1.15) | 175 µs (1.00) | 238 µs (1.35) | 231 µs (1.31) | 284 µs (1.62) |
| List of 100 rows | 418 µs | 333 µs (0.80) | 705 µs (1.69) | 324 µs (0.77) | 352 µs (0.84) | 359 µs (0.86) | 459 µs (1.10) |
| Project 200 rows to a DTO | 429 µs | 513 µs (1.19) | 585 µs (1.36) | 421 µs (0.98) | 768 µs (1.79) | 453 µs (1.06) | 685 µs (1.60) |
| Filter, sort, page of 20 rows | 360 µs | 438 µs (1.21) | 536 µs (1.49) | 275 µs (0.76) | 426 µs (1.18) | 336 µs (0.93) | 538 µs (1.49) |

No library prepares its statements automatically in this run. An application that gives Frelis SPO a connection string has this
[on by default](postgresql.md): in a separate short measurement on the same machine in December it took the page of 20 rows from 341 to 249 µs with
Frelis SPO, and from 269 to 201 µs with Dapper when switched on there too.

Frelis SPO is close to Dapper at the single row and the projection and slower than Dapper at the list and the page; it is slower than
hand-written code in all four. RepoDB is level at the single row and the projection and faster at the list and the page; linq2db, FreeSql and NPoco are
faster at the list, NPoco also at the page. Frelis SPO is faster than EF Core in all four scenarios and allocates more than Dapper in all of them.

Compared with the run of 2026-12-26 (development version after 0.1.0-alpha.8) the times changed by less than 10%. Frelis SPO allocates more than it did then:
63.6 KB instead of 48.1 KB for the list, 7.2 KB instead of 5.4 KB for the single row.

The full report, with the variants not shown here (long-lived sessions, read-only and tracked), is in
[`benchmarks/baseline/main-735fde8f`](https://github.com/skvorc-dev/FrelisSPO/tree/main/benchmarks/baseline/main-735fde8f). The rules of the comparison are in
[docs/benchmarks-method.md](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/benchmarks-method.md).

**Not shown yet:** writes on PostgreSQL, and SQL Server.

## Line-of-business get by key, three modes

A business entity read by key. In company mode every read is limited to the user's three companies. In secured mode it is limited to
one tenant and a row rule. EF Core (query filters), Dapper and the hand-written code (the same conditions in SQL) apply the same
restriction, and the run checks that all four return the same row.

| Mode | Frelis SPO | Dapper | EF Core | Hand-written |
|---|---:|---:|---:|---:|
| Plain | 16.4 µs | 30.3 µs (1.85) | 228.3 µs (13.88) | 17.6 µs (1.07) |
| Company | 32.0 µs | 40.2 µs (1.25) | 277.3 µs (8.66) | 29.2 µs (0.91) |
| Secured | 31.7 µs | 33.8 µs (1.07) | 235.0 µs (7.42) | 21.5 µs (0.68) |

Allocations: Plain 4.9 KB (Frelis SPO), 6.4 KB (Dapper), 66.6 KB (EF Core), 1.7 KB (hand-written); Company 9.9, 6.5, 78.6 and 2.6 KB;
Secured 12.2, 6.3, 67.1 and 2.1 KB. In company and secured mode Frelis SPO allocates more than Dapper and the hand-written code.

## Run it yourself

```bash
dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release -- \
  --filter '*InsertBenchmarks*' '*GetByKeyBenchmarks*' '*UpdateBenchmarks*' '*QueryFilterBenchmarks*' '*ProjectionBenchmarks*' '*LobGetByKeyBenchmarks*'
```

The inserts and updates with the long warm-up:

```bash
dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release -- \
  --filter '*.InsertBenchmarks*' '*.UpdateBenchmarks*' --warmupCount 150 --iterationCount 50
```

The PostgreSQL reads, with a connection string to an empty test database of your own:

```bash
export FRANKENSPO_PG_COMPARISON="Host=...;Database=...;Username=...;Password=..."
dotnet run --project benchmarks/comparison/Frelis.SPO.Benchmarks.Comparison -c Release -- --full --provider postgresql --filter '*'
```

If a scenario looks unfair to one of the libraries, please open an [issue](https://github.com/skvorc-dev/FrelisSPO/issues): we will
fix the scenario, not the numbers.
