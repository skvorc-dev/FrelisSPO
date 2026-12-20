# Benchmarks

**Experimental, one run.** The numbers below come from one run of commit `8a0236ce` (0.1.0-alpha.6) on 2026-12-19. Your hardware, database and model
will give other numbers. Each of the four libraries runs the same scenario against the same SQLite database file.

- **Machine:** Intel Core i5-7500T (4 cores), Ubuntu 26.04.1 LTS, .NET 10.0.16, BenchmarkDotNet 0.15.8.
- **Raw reports:** [`benchmarks/baseline/main-8a0236ce`](https://github.com/skvorc-dev/FrelisSPO/tree/main/benchmarks/baseline/main-8a0236ce).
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

**Not shown yet:** PostgreSQL and SQL Server results of the comparison suite will follow. Everything above is SQLite. You can run that suite
yourself with `benchmarks/run-comparison.sh`.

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

If a scenario looks unfair to one of the libraries, please open an [issue](https://github.com/skvorc-dev/FrelisSPO/issues): we will
fix the scenario, not the numbers.
