# Baseline: main at 3399edc7 (nightly of 2026-12-05)

Commit `3399edc7` (#875). The run is the nightly of 2026-12-05; its copy of the repository was behind `main`, so it measured this older
commit. Runner: Ubuntu 26.04.1 LTS container on an Intel Core i5-7500T (4 cores), .NET SDK 10.0.114, runtime 10.0.14, BenchmarkDotNet
0.15.8. One run, not an average. **Reference only: not gated.**

Only FrankenSPO and the hand-written data access of the same suites are recorded here. "Ratio" is FrankenSPO over hand-written.

## Standard scenarios, SQLite

| Scenario | Mean | StdDev | Allocated | Hand-written mean | Hand-written allocated | Ratio |
|---|---:|---:|---:|---:|---:|---:|
| Get by key (`GetByKeyBenchmarks`) | 59.28 µs | 0.338 µs | 13.23 KB | 16.50 µs | 1.62 KB | 3.59 |
| Insert 1 row | 408.9 µs | 30.84 µs | 17.94 KB | – | – | – |
| Insert 1000 rows (median 6.90 ms) | 9.42 ms | 4.69 ms | 2228.81 KB | – | – | – |
| Update 100 rows | 2.453 ms | 0.439 ms | 182.81 KB | – | – | – |
| Query 100 rows with a filter | 329.2 µs | 1.83 µs | 73.86 KB | – | – | – |
| Project 100 rows to a DTO | 163.5 µs | 1.25 µs | 35.42 KB | – | – | – |

## Line-of-business get by key (card P1.F6.1, `LobGetByKeyBenchmarks`)

| Mode | Provider | Mean | StdDev | Allocated | Hand-written mean | Hand-written allocated | Ratio |
|---|---|---:|---:|---:|---:|---:|---:|
| Plain | SQLite | 11.66 µs | 0.135 µs | 4.84 KB | 16.99 µs | 1.62 KB | 0.69 |
| Company | SQLite | 26.54 µs | 0.132 µs | 9.69 KB | 27.29 µs | 2.40 KB | 0.97 |
| Secured | SQLite | 24.87 µs | 0.167 µs | 10.94 KB | 20.66 µs | 1.90 KB | 1.20 |
| Plain | PostgreSQL | 11.07 ms | 0.101 ms | 45.98 KB | – | – | – |
| Company | PostgreSQL | 11.24 ms | 0.139 ms | 49.49 KB | – | – | – |
| Secured | PostgreSQL | 11.10 ms | 0.140 ms | 53.06 KB | – | – | – |

## Middle tier round trip, SQLite (`RoundTripBenchmarks`, in process)

| Scenario | Local mean | Local allocated | Remote mean | Remote allocated | Remote / local |
|---|---:|---:|---:|---:|---:|
| Get by key | 18.22 µs | 5.26 KB | 445.32 µs | 143.77 KB | 24.44 |
| Commit one object with a sequential number | 94.79 µs | 14.2 KB | 707.32 µs | 161.08 KB | 7.46 |
| Commit 100 objects | 1.237 ms | 345.57 KB | 4.265 ms | 1686.6 KB | 3.45 |
| Filtered list of 100 | 586.85 µs | 58.1 KB | 2.701 ms | 873.12 KB | 4.60 |
