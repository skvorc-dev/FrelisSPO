## Baseline: main at 26327db

Commit `26327db`, after P1.F3.8 made the EF Core entity map the same table and columns as FrankenSPO's. Runner: a developer workstation (AMD Ryzen 7 4800H, 16 logical cores), Linux, .NET 10.0.14, BenchmarkDotNet 0.15.8, short job, JSON exporter. Run on 2026-11-09 with the same commands and the same one-rerun rule as the `benchmark-gate` workflow; a slower case shows its rerun ratio. Single run, not an average: a short job on a shared machine is noisy (a case can swing by a factor of two between runs), which is why the gate reruns once. **Reference only: not gated, not a claim.**

Medians from BenchmarkDotNet. A ratio below 1 means FrankenSPO is faster. Gate: FrankenSPO/EF Core must not be more than 5 % above 1 (D-108); a slower case is rerun once and the rerun decides. Dapper is reported, never gated.

| Scenario | FrankenSPO | EF Core | FrankenSPO / EF Core | Rerun ratio | Dapper | FrankenSPO / Dapper | Result |
|---|---:|---:|---:|---:|---:|---:|---|
| InsertBenchmarks (Count=1) | 5.28 ms | 5.50 ms | 0.959 | – | 3.37 ms | 1.567 | reference: not slower than EF Core |
| InsertBenchmarks (Count=1000) | 39.72 ms | 162.49 ms | 0.244 | – | 16.96 ms | 2.342 | reference: not slower than EF Core |
| GetByKeyBenchmarks | 133.45 µs | 170.93 µs | 0.781 | – | 21.04 µs | 6.342 | reference: not slower than EF Core |
| UpdateBenchmarks | 5.72 ms | 13.28 ms | 0.431 | – | 4.46 ms | 1.283 | reference: not slower than EF Core |
| QueryFilterBenchmarks | 402.24 µs | 436.85 µs | 0.921 | – | 208.40 µs | 1.930 | reference: not slower than EF Core |
| ProjectionBenchmarks | 242.25 µs | 274.61 µs | 0.882 | – | 88.01 µs | 2.752 | reference: not slower than EF Core |

Reference only: not gated.

