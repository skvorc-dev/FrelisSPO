## Baseline: main at fa94407 (P1.F6a.1)

Commit `fa94407` with P1.F6a.1 (Dapper methods map to the plain `BenchmarkRow` class instead of `BenchmarkItem`, so Dapper no longer pays for FrankenSPO's setter change tracking). Runner: a developer workstation (AMD Ryzen 7 4800H, 16 logical cores), Linux, .NET 10.0.14, BenchmarkDotNet 0.15.8, short job, JSON exporter. Run on 2026-11-10 with the same commands and the same one-rerun rule as the `benchmark-gate` workflow; a slower case shows its rerun ratio. Single run, not an average: a short job on a shared machine is noisy. **Reference only: not gated, not a claim.**

Medians from BenchmarkDotNet. A ratio below 1 means FrankenSPO is faster. Gate: FrankenSPO/EF Core must not be more than 5 % above 1 (D-108); a slower case is rerun once and the rerun decides. Dapper is reported, never gated.

| Scenario | FrankenSPO | EF Core | FrankenSPO / EF Core | Rerun ratio | Dapper | FrankenSPO / Dapper | Result |
|---|---:|---:|---:|---:|---:|---:|---|
| InsertBenchmarks (Count=1) | 1.50 ms | 2.06 ms | 1.199 | 0.731 | 1.35 ms | 1.112 | reference: slower in the first run, rerun shown |
| InsertBenchmarks (Count=1000) | 30.81 ms | 147.22 ms | 0.209 | – | 17.22 ms | 1.790 | reference: not slower than EF Core |
| GetByKeyBenchmarks | 33.23 µs | 1.03 ms | 0.032 | – | 23.66 µs | 1.405 | reference: not slower than EF Core |
| UpdateBenchmarks | 9.85 ms | 23.30 ms | 0.423 | – | 5.66 ms | 1.738 | reference: not slower than EF Core |
| QueryFilterBenchmarks | 373.01 µs | 1.06 ms | 0.351 | – | 216.81 µs | 1.720 | reference: not slower than EF Core |
| ProjectionBenchmarks | 182.17 µs | 299.67 µs | 0.608 | – | 97.08 µs | 1.876 | reference: not slower than EF Core |

Reference only: not gated.
