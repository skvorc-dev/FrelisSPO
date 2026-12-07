# Benchmarks

**Experimental, one run.** The numbers below come from one run of commit `8a8e2f1` on 2026-12-07. Your hardware, database and model
will give other numbers. Each of the four libraries runs the same scenario against the same SQLite database file.

- **Machine:** Intel Core i5-7500T (4 cores), Ubuntu 26.04 in a container, .NET 10.0.14, BenchmarkDotNet 0.15.8.
- **Raw reports:** [`benchmarks/baseline/main-8a8e2f1`](https://github.com/skvorc-dev/FrelisSPO/tree/main/benchmarks/baseline/main-8a8e2f1).
- **The suite:** [`benchmarks/Frelis.SPO.Benchmarks`](https://github.com/skvorc-dev/FrelisSPO/tree/main/benchmarks/Frelis.SPO.Benchmarks)
  (scenarios and setup), with how to run it in [docs/benchmarks.md](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/benchmarks.md).
- **On every change:** the [benchmark gate](https://github.com/skvorc-dev/FrelisSPO/actions/workflows/benchmark-gate.yml) runs the five
  standard scenarios on a GitHub runner and puts the ratios into the job summary. It uses short runs, so its numbers are rougher than these.

## How each library is called

Every call starts fresh, as one request of an application would:

- **Frelis SPO:** a new ObjectSpace for each call, opened from the model.
- **EF Core:** a new `DbContext` for each call; reads use `AsNoTracking`. No context pooling and no compiled queries.
- **Dapper** and **hand-written ADO.NET:** a new connection for each call and SQL written by hand.

Connection pooling is on for all of them. Lower is better; the ratio is the time against Frelis SPO.

## Results (SQLite)

| Scenario | Frelis SPO | Dapper | EF Core | Hand-written |
|---|---:|---:|---:|---:|
| Get one row by key | 24.5 µs | 35.0 µs (1.44) | 350.9 µs (14.5) | 21.4 µs (0.88) |
| Insert 1 row and commit | 286 µs | 197 µs (0.69) | 1,089 µs (3.84) | — |
| Insert 1,000 rows and commit | 13.8 ms | 7.4 ms (0.64) | 37.5 ms (3.25) | — |
| Load 100 rows, change them, commit | 2.79 ms | 1.99 ms (0.72) | 14.40 ms (5.22) | — |
| Query 100 rows with a filter | 284 µs | 321 µs (1.13) | 557 µs (1.96) | — |
| Project 100 rows to a DTO | 118 µs | 116 µs (0.98) | 353 µs (3.00) | — |

Memory allocated per call:

| Scenario | Frelis SPO | Dapper | EF Core | Hand-written |
|---|---:|---:|---:|---:|
| Get one row by key | 4.8 KB | 3.3 KB | 66.9 KB | 1.7 KB |
| Insert 1 row and commit | 8.0 KB | 5.1 KB | 76.2 KB | — |
| Insert 1,000 rows and commit | 2,219 KB | 2,697 KB | 11,990 KB | — |
| Load 100 rows, change them, commit | 173 KB | 205 KB | 991 KB | — |
| Query 100 rows with a filter | 65 KB | 52 KB | 139 KB | — |
| Project 100 rows to a DTO | 27 KB | 13 KB | 97 KB | — |

The 1,000-row insert varied widely between iterations (median 12.8 ms for Frelis SPO). Batched writes are planned, see [Speed](performance.md).

## Line-of-business get by key, three modes

A business entity read by key. In company mode every read is limited to the user's three companies. In secured mode it is limited to
one tenant and a row rule. EF Core (query filters), Dapper and the hand-written code (the same conditions in SQL) apply the same
restriction, and the run checks that all four return the same row.

| Mode | Frelis SPO | Dapper | EF Core | Hand-written |
|---|---:|---:|---:|---:|
| Plain | 16.9 µs | 31.6 µs (1.87) | 243.2 µs (14.4) | 19.6 µs (1.16) |
| Company | 34.6 µs | 42.4 µs (1.23) | 300.4 µs (8.69) | 30.4 µs (0.88) |
| Secured | 31.3 µs | 34.1 µs (1.09) | 255.9 µs (8.17) | 22.7 µs (0.73) |

## Run it yourself

```bash
dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release -- \
  --filter '*InsertBenchmarks*' '*GetByKeyBenchmarks*' '*UpdateBenchmarks*' '*QueryFilterBenchmarks*' '*ProjectionBenchmarks*' '*LobGetByKeyBenchmarks*'
```

If a scenario looks unfair to one of the libraries, please open an [issue](https://github.com/skvorc-dev/FrelisSPO/issues): we will
fix the scenario, not the numbers.
