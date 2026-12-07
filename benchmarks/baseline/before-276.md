## Baseline: commit before #276 (081223b^)

Commit `5d5037e` (parent of `081223b`, the three base classes), before the benchmark entity moved to a base class. Runner: a developer workstation (AMD Ryzen 7 4800H, 16 logical cores), Linux, .NET 10.0.14, BenchmarkDotNet 0.15.8, short job, JSON exporter. Run on 2026-11-09 with the same commands and the same one-rerun rule as the `benchmark-gate` workflow; a slower case shows its rerun ratio. Single run, not an average: a short job on a shared machine is noisy (a case can swing by a factor of two between runs), which is why the gate reruns once. **Reference only: not gated, not a claim.**

Medians from BenchmarkDotNet. A ratio below 1 means FrankenSPO is faster. Gate: FrankenSPO/EF Core must not be more than 5 % above 1 (D-108); a slower case is rerun once and the rerun decides. Dapper is reported, never gated.

| Scenario | FrankenSPO | EF Core | FrankenSPO / EF Core | Rerun ratio | Dapper | FrankenSPO / Dapper | Result |
|---|---:|---:|---:|---:|---:|---:|---|
| InsertBenchmarks (Count=1) | 2.04 ms | 5.30 ms | 2.597 | 0.384 | 1.59 ms | 1.277 | reference: slower in the first run, rerun shown |
| InsertBenchmarks (Count=1000) | 34.07 ms | 153.06 ms | 0.223 | – | 14.26 ms | 2.389 | reference: not slower than EF Core |
| GetByKeyBenchmarks | 125.91 µs | 177.51 µs | 0.709 | – | 18.85 µs | 6.678 | reference: not slower than EF Core |
| UpdateBenchmarks | 8.30 ms | 13.29 ms | 0.624 | – | 3.32 ms | 2.499 | reference: not slower than EF Core |
| QueryFilterBenchmarks | 453.79 µs | 340.23 µs | 1.075 | 1.334 | 145.98 µs | 3.109 | reference: slower in the first run, rerun shown |
| ProjectionBenchmarks | 242.66 µs | 260.76 µs | 0.931 | – | 86.09 µs | 2.819 | reference: not slower than EF Core |

Reference only: not gated.

