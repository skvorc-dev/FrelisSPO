## Baseline: main at ed6a086 (P1.F6b.2), get-by-key only

Commit `ed6a086`, with the statement cache core (P1.F6b.1) and the cached select-by-key (P1.F6b.2). Only the **get-by-key** scenario of the five was run, because only get-by-key uses the cache so far; the other four scenarios are unchanged by this step and are not re-recorded here. Runner: Intel Core i7-10750H, Linux, .NET 10.0.115, BenchmarkDotNet 0.15.8, short job, **in-process** (the out-of-process build timed out under load), `nice -n 19`. Single run, not an average. **Reference only: not gated, not a claim.**

**The machine was heavily loaded** (load average 18.5 before and 30 to 32 after, 16 logical cores, other builds and test gates running), so the times below are noise and are shown only so nobody reads them as a result. The allocation column does not depend on the load and is the number this baseline records.

| GetByKeyBenchmarks (SQLite) | Before the cache (the commit before P1.F6b.2) | After (`ed6a086`) |
|---|---:|---:|
| FrankenSPO, allocated per get in a fresh ObjectSpace | 7.77 KB | **6.44 KB** (-17 %) |
| Dapper, allocated | 2.49 KB | 2.49 KB |
| EF Core, allocated | 65.25 KB | 65.53 KB |
| FrankenSPO, mean (load average) | 82.15 µs (18.5) | 155.6 µs (30.7) |
| Dapper, mean (load average) | 26.15 µs (18.5) | 181.1 µs (30.7) |
| FrankenSPO / Dapper, same run | 3.1 | 0.9 (both off by load, error bars larger than the mean) |

What the saving is: the SQL text of the select-by-key is rendered once per entity and scope shape instead of on every get. What this baseline does **not** show: a speed-up. Rerun on a quiet machine before quoting a time.
