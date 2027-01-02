# Benchmark baselines

Reference summaries of the five standard scenarios, produced by `benchmarks/tools/gate_compare.py compare
--reference-only` from BenchmarkDotNet JSON reports. They record where Frelis SPO stood against EF Core and Dapper at a
point in time. They are **not gated and not compared against**: the gate compares Frelis SPO with EF Core in the same run
(see [docs/benchmarks.md](../../docs/benchmarks.md)).

- `before-276.md`: the commit before #276 (`081223b^`), with the earlier plain benchmark entity.
- `main-26327db.md`: `main` with the same table and columns for EF Core.
- `main-3f0b1af.md`: `main` after the typed connection path and the SQLite schema-check-once change: the five scenarios with change tracking by setters and the typed row path.
- `main-ed6a086.md`: `main` after the statement cache: the get-by-key scenario before and after the statement cache, allocation only (the machine was loaded).
- `main-fa94407.md`: `main` with the change that made Dapper methods read into the plain `BenchmarkRow` class instead of `BenchmarkItem`.
- `main-3399edc.md`: the nightly of 2026-12-05 (Frelis SPO and hand-written data access only): the standard scenarios, the line-of-business get by
  key in three modes on SQLite and PostgreSQL, and the middle tier round trip. Superseded on the site by `main-8a8e2f1`.
- `main-8a8e2f1/`: a full run of 2026-12-07 at commit `8a8e2f1`, Frelis SPO, Dapper, EF Core and hand-written ADO.NET on SQLite, the
  BenchmarkDotNet reports as they came out. Superseded on the site by `main-8a0236ce/`.
- `main-8a0236ce/`: the nightly of 2026-12-19 at commit `8a0236ce` (0.1.0-alpha.6), the same six reports, on SQLite, with the .NET 10.0.16
  runtime. The numbers of `site/benchmarks.md`. The line-of-business report also holds Frelis SPO-only rows for PostgreSQL and SQL Server,
  measured with connection pooling off, so the PostgreSQL rows (about 11 ms) are mostly the cost of opening a new connection per call.
- `main-50d0c57b/`: the reads of the comparison suite on PostgreSQL 18 (2026-12-26, commit `50d0c57b`, after 0.1.0-alpha.8), all libraries, connection
  pooling on, the BenchmarkDotNet report as it came out. The PostgreSQL numbers of `site/benchmarks.md`. BenchmarkDotNet shortens the long names: the
  three `frank(...)` groups are, from top to bottom, long-lived tracked, read-only and short-lived tracked; the two `nhibe(...)acked` groups are
  long-lived and short-lived; `efcor(...)cking` is `AsNoTracking`. The column "TempFile" has no meaning on PostgreSQL.

## The baseline of the line-of-business scenarios

The `Lob*` scenarios (company and secured mode, read-only list, include, page, commits, the hand-written get-by-key) have **no recorded
baseline yet**. The maintainer records it on the test server, so that it is the "before" of all later speed work, with the
same file layout as above and a header that names the hardware, the operating system, the .NET version and the package versions
(BenchmarkDotNet prints them at the top of its run output). Nothing is estimated here: the numbers come from that run.

```bash
dotnet build benchmarks/Frelis.SPO.Benchmarks -c Release
dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release --no-build -- \
  --filter '*Lob*Benchmarks*' --job short --exporters json --artifacts out/lob
python3 benchmarks/tools/gate_compare.py compare --first out/lob --scenarios lob --reference-only \
  --title "Line-of-business scenarios at <commit>" --note "<hardware, OS, .NET, package versions>" > benchmarks/baseline/main-<commit>-lob.md
```

With `FRANKENSPO_PG` set, a second run (`--artifacts out/lob-pg`, `--report-only`) records the PostgreSQL table next to it.

