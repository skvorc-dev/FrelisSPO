## Baseline: main at 3f0b1af

Commit `3f0b1af`, after P1.F2.9 (typed connection path) and the SQLite schema-check-once change. Runner: a developer workstation (AMD Ryzen 7 4800H, 16 logical cores), Linux, .NET 10.0.14, BenchmarkDotNet 0.15.8, short job, JSON exporter. Run on 2026-11-10 with the same commands as the `benchmark-gate` workflow; no case was slower than EF Core, so there was no rerun. Single run, not an average: a short job on a shared machine is noisy. **Reference only: not gated, not a claim.**

Medians from BenchmarkDotNet. A ratio below 1 means FrankenSPO is faster. Gate: FrankenSPO/EF Core must not be more than 5 % above 1 (D-108); a slower case is rerun once and the rerun decides. Dapper is reported, never gated.

| Scenario | FrankenSPO | EF Core | FrankenSPO / EF Core | Rerun ratio | Dapper | FrankenSPO / Dapper | Result |
|---|---:|---:|---:|---:|---:|---:|---|
| InsertBenchmarks (Count=1) | 5.26 ms | 5.63 ms | 0.934 | – | 4.85 ms | 1.084 | reference: not slower than EF Core |
| InsertBenchmarks (Count=1000) | 27.65 ms | 112.58 ms | 0.246 | – | 15.67 ms | 1.765 | reference: not slower than EF Core |
| GetByKeyBenchmarks | 27.07 µs | 139.87 µs | 0.194 | – | 14.06 µs | 1.925 | reference: not slower than EF Core |
| UpdateBenchmarks | 4.89 ms | 10.16 ms | 0.482 | – | 5.98 ms | 0.818 | reference: not slower than EF Core |
| QueryFilterBenchmarks | 299.26 µs | 322.25 µs | 0.929 | – | 209.83 µs | 1.426 | reference: not slower than EF Core |
| ProjectionBenchmarks | 131.18 µs | 232.41 µs | 0.564 | – | 81.52 µs | 1.609 | reference: not slower than EF Core |

Reference only: not gated.

