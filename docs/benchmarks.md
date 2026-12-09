# Frelis SPO Benchmarks

> Frelis SPO aims to be significantly faster than EF Core; the [EF Core speed gate](#ef-core-speed-gate) checks it in CI.

This document describes the benchmark methodology and comparative performance numbers for Frelis SPO against **Dapper** and **Entity Framework Core (EF Core)** on SQLite.

The benchmark suite lives in `benchmarks/Frelis.SPO.Benchmarks` and is built using [BenchmarkDotNet](https://benchmarkdotnet.org/). Dapper and EF Core SQLite are benchmark-only references; they are recorded in `THIRD-PARTY-NOTICES.md` and are never referenced by any Frelis SPO library.

The benchmark project is included in `FrankenSPO.slnx` and is validated for compilation during CI. The five standard scenarios are gated in the [speed gate](#ef-core-speed-gate), the [line-of-business scenarios](#line-of-business-scenarios) run in the same job and are reported; everything else runs by hand.

---

## Methodology

All benchmarks operate against a file-based SQLite database configured with production-grade database settings:

- **PRAGMAs**:
  - `PRAGMA journal_mode = WAL;` (Write-Ahead Logging)
  - `PRAGMA foreign_keys = ON;`
  - `PRAGMA busy_timeout = 5000;`
- **Schema & Indexes**:
  - Table `benchmark_items` storing Guid primary key (`Id` stored as lowercase hyphenated text matching `SpoGuidFormat.TextLower`), the two audit times `CreatedAt` and `ModifiedAt` (UTC ticks as integers, the default `SpoDateTimeFormat.Ticks`), the empty user columns `CreatedBy` and `ModifiedBy`, string `Name`, string `Description`, and integer `Value`. SQLite matches column names without regard to case, so the lowercase names in the SQL below read the same columns.
  - Secondary index on `value`: `CREATE INDEX ix_benchmark_items_value ON benchmark_items (value);`.

### Benchmark entity

`BenchmarkItem` derives from `SPOBaseObject` with soft delete and versioning switched off (`[SpoSoftDelete(false)]`,
`[SpoVersioning(false)]`), so each row carries `Id`, `CreatedAt`, `ModifiedAt`, `CreatedBy`, `ModifiedBy` (empty here) and the three data columns. The two time columns
are the audit floor and cannot be switched off. The Dapper and EF Core runs write and read the same table like for like
: the EF Core model maps the same columns, ignores the base properties that have no column, Dapper reads into a plain `BenchmarkRow` class with the same columns (so it does not pay for Frelis SPO's setter change tracking), and both competitors set
`CreatedAt` and `ModifiedAt` themselves where Frelis SPO stamps them on save (insert: both times; update: `ModifiedAt`).

The measured numbers of the current speed page, with the get-by-key ratio against hand-written data access, are in [`main-3399edc.md`](../benchmarks/baseline/main-3399edc.md).

The Results table below is older (the earlier plain four-column entity) and has not been re-measured. Current figures are in the gate's job summary and, as one-off references, in `benchmarks/baseline/`; the latest is [`main-fa94407.md`](../benchmarks/baseline/main-fa94407.md).

### Measured Cases

Five core database operations are evaluated across all three frameworks:

1. **Insert 1 row and 1000 rows**:
   - Evaluates single-row insert and 1000-row batch insert in a single save / transaction.
   - Frelis SPO: `space.CreateObject<BenchmarkItem>()`, the property assignments, then `space.CommitChanges()`.
   - Dapper: Parameterized `INSERT` executed over a single transaction.
   - EF Core: the entities are added to the `DbSet` and the context is saved once.
2. **Get by key**:
   - Looks up a single row by its `Guid` primary key from a seeded 1000-row table.
   - Frelis SPO: `space.GetObjectByKey<BenchmarkItem>(key)`.
   - Dapper: `connection.QuerySingleOrDefault<BenchmarkRow>("... WHERE id = @Id", ...)`.
   - EF Core: `context.Items.AsNoTracking().FirstOrDefault(x => x.Id == key)`.
3. **Query 100 rows with a filter**:
   - Queries 100 rows matching `value >= 100 AND value < 200` from a 1000-row table.
   - Frelis SPO: `space.Query<BenchmarkItem>().Where(...).ToList()`.
   - Dapper: `connection.Query<BenchmarkRow>("... WHERE value >= 100 AND value < 200").AsList()`.
   - EF Core: `context.Items.AsNoTracking().Where(...).ToList()`.
4. **Project 100 rows to a DTO**:
   - Queries 100 rows and projects `Name` and `Value` into a lightweight `BenchmarkDto`.
   - Frelis SPO: `space.Query<BenchmarkItem>().Where(...).Select(x => new BenchmarkDto(x.Name, x.Value)).ToList()`.
   - Dapper: `connection.Query<BenchmarkDto>("SELECT name AS Name, value AS Value ...").AsList()`.
   - EF Core: `context.Items.Where(...).Select(x => new BenchmarkDto(x.Name, x.Value)).ToList()`.
5. **Update 100 rows**:
   - Modifies the `description` column across 100 existing rows in a single save / transaction.
   - Frelis SPO: Loads 100 items in an `ObjectSpace`, modifies properties, and calls `space.CommitChanges()` (a commit writes only the columns whose change bit the property setters set).
   - Dapper: Loads 100 rows, updates in-memory list, and issues a parameterized batch `UPDATE` inside an explicit transaction.
   - EF Core: Loads 100 entities in `DbContext`, modifies property values, and saves the context once.

---

## Results

**Environment:**
- **CPU**: AMD Ryzen 7 4800H with Radeon Graphics
- **Runtime**: .NET 10.0.14, X64 RyuJIT x86-64-v3, Linux
- **BenchmarkDotNet**: v0.15.8

| Operation | Framework | Mean | Ratio | Allocated | Alloc Ratio |
|---|---|---:|---:|---:|---:|
| **Insert 1 row** | Frelis SPO | 1.60 ms | 1.00 | 16.11 KB | 1.00 |
| | Dapper | 1.43 ms | 0.89 | 4.06 KB | 0.25 |
| | EF Core | 2.11 ms | 1.32 | 55.75 KB | 3.46 |
| **Insert 1000 rows** | Frelis SPO | 43.92 ms | 1.00 | 4,728.60 KB | 1.00 |
| | Dapper | 13.51 ms | 0.31 | 1,838.16 KB | 0.39 |
| | EF Core | 137.26 ms | 3.12 | 8,520.52 KB | 1.80 |
| **Get by key** | Frelis SPO | 231.99 µs | 1.00 | 12.59 KB | 1.00 |
| | Dapper | 23.25 µs | 0.10 | 2.22 KB | 0.18 |
| | EF Core | 746.83 µs | 3.22 | 48.21 KB | 3.83 |
| **Query 100 rows (filter)** | Frelis SPO | 433.82 µs | 1.00 | 149.34 KB | 1.00 |
| | Dapper | 198.86 µs | 0.46 | 37.31 KB | 0.25 |
| | EF Core | 492.70 µs | 1.14 | 107.20 KB | 0.72 |
| **Project 100 rows (DTO)** | Frelis SPO | 352.67 µs | 1.00 | 41.05 KB | 1.00 |
| | Dapper | 104.45 µs | 0.30 | 12.95 KB | 0.32 |
| | EF Core | 420.08 µs | 1.19 | 77.97 KB | 1.90 |
| **Update 100 rows** | Frelis SPO | 23.11 ms | 1.00 | 476.75 KB | 1.00 |
| | Dapper | 6.08 ms | 0.26 | 144.83 KB | 0.30 |
| | EF Core | 33.97 ms | 1.47 | 848.80 KB | 1.78 |

### What changed since the first baseline

The first baseline (`main-26327db.md`) was taken after the benchmark entity was converted to the one entity model. Since then Frelis SPO added change tracking by generated setters, generated typed row readers and writers for both providers, the typed connection path in Core, and a once-per-model schema check for SQLite file databases. Ratios are Frelis SPO / EF Core, medians, lower is better; both columns are single short-job runs on one workstation.

| Scenario | `main-26327db` | `main-3f0b1af` (typed rows) |
|---|---:|---:|
| Insert, 1 row | 0.959 | 0.934 |
| Insert, 1000 rows | 0.244 | 0.246 |
| Get by key | 0.781 | 0.194 |
| Update, 100 rows | 0.431 | 0.482 |
| Query, 100 rows with a filter | 0.921 | 0.929 |
| Project, 100 rows to a DTO | 0.882 | 0.564 |

Reading it: reading rows through generated typed readers cut Frelis SPO's own time most where rows are read (get by key about 133 µs to 27 µs, projection about 242 µs to 131 µs). Update stays well ahead of EF Core; both medians fell (Frelis SPO 5.72 ms to 4.89 ms, EF Core 13.28 ms to 10.16 ms), so the ratio change is within run-to-run noise. The EF Core benchmark entity did not build from the audit-column change (#316) to #321, so no comparison exists for those commits. Read differences of a few percent as noise.

**The QueryFilter scenario was unstable during that work.** Its ratio sat close to 1 and crossed it in some runs (for example a first run above 1.05 whose rerun passed, and a nightly run at 1.03); the gate's one rerun and 5 % margin absorbed it each time. The gate is therefore **not a required check** and stays advisory until QueryFilter is stable and the gate has run for two weeks without a false failure.

---

## EF Core speed gate

The `benchmark-gate` workflow (`.github/workflows/benchmark-gate.yml`) compares Frelis SPO with EF Core on the
five standard scenarios: `InsertBenchmarks` (1 and 1000 rows, so two cases), `GetByKeyBenchmarks`, `UpdateBenchmarks`,
`QueryFilterBenchmarks` and `ProjectionBenchmarks`. The large-model and PostgreSQL benchmarks are not part of it; the [line-of-business scenarios](#line-of-business-scenarios) run beside it and are reported, not gated.

**When it runs.** On pull requests that touch `src/**`, `benchmarks/**` (which includes the gate scripts) or the workflow
itself, and on every push to `main`. It needs a Linux runner, no secrets, and `contents: read` only.

**How it decides.**

1. The job first runs the unit tests of the gate script, then builds the benchmarks and runs the five scenario classes in
   Release with BenchmarkDotNet's short job and the JSON exporter.
2. For each case, `benchmarks/tools/gate_compare.py` divides Frelis SPO's **median** by EF Core's median. A ratio of 1 or
   below passes at once.
3. A case in which Frelis SPO is slower than EF Core is **rerun once** (its scenario class runs again, and both frameworks
   are measured again). The gate fails only if the rerun's median is **more than 5 %** slower than EF Core's. A case that is
   slower in the first run and within 5 % (or faster) in the rerun passes.
4. A missing scenario, a missing `Frelis SPO` or `EFCore` method, or an unreadable report fails the gate with a message that
   names it.

**What you see.** The job summary (`$GITHUB_STEP_SUMMARY`) holds a table with the medians, Frelis SPO/EF Core, the rerun ratio
where there was one, Frelis SPO/Dapper, and a pass or fail per case. Dapper is **reported but never gated**: it is a direction,
not a target. A ratio below 1 means Frelis SPO is faster.

**Limits.** The short job on a shared runner is noisy; the one rerun and the 5 % margin are what keep that from failing the
build, not a promise that every run is exact. The gate says nothing about allocations, large models or PostgreSQL.

**Not a required check yet.** Until it has run for two weeks without a false failure, and its QueryFilter scenario has been stable, it is advisory: a red gate is looked at,
but does not block a merge. Then it becomes a required check, and its path filter moves inside the job so that it
always reports (a required check that never starts would block every pull request that does not touch code).

**Run it locally.** (`*GetByKeyBenchmarks*` also matches the line-of-business class `LobGetByKeyBenchmarks`; the compare step judges only the classes it is told to with `--scenarios`.)

```bash
dotnet build benchmarks/Frelis.SPO.Benchmarks -c Release
dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release --no-build -- \
  --filter '*InsertBenchmarks*' '*GetByKeyBenchmarks*' '*UpdateBenchmarks*' '*QueryFilterBenchmarks*' '*ProjectionBenchmarks*' \
  --job short --exporters json --artifacts out/first
python3 benchmarks/tools/gate_compare.py slower out/first      # scenario classes to rerun, if any
python3 benchmarks/tools/gate_compare.py compare --first out/first --rerun out/rerun
python3 -m unittest discover -s benchmarks/tools -p 'test_gate_compare.py'
```

**Baselines.** `benchmarks/baseline/` holds three reference summaries from the same scenarios: the commit before #276,
`main-26327db` and `main-3f0b1af`. They are single runs on one workstation, for orientation only; the gate never reads them.

---

## Line-of-business scenarios

The five standard scenarios measure one plain table. An application of the kind Frelis SPO is built for runs in company mode, under
security rules and with field access, and reads includes and pages. These scenarios measure that, so later speed work shows
a gain or a regression there. They live in the same project (`benchmarks/Frelis.SPO.Benchmarks`, the `Lob*` classes) and use the
same job, the same JSON reports and the same script.

**Modes.** Tenant mode and company mode belong to a whole model, so each mode has its own classes and tables with the same columns:

| Mode | Classes | What is on |
|---|---|---|
| Plain | `BenchmarkItem`, `PlainOwner`, `PlainChild` | nothing: no tenant, no company, no restriction |
| Company | `CompanyItem`, `CompanyOwner`, `CompanyChild` | company mode, `[SpoCompanyOwned]`, three active companies, the rows spread over all three |
| Secured | `SecuredItem`, `SecuredOwner`, `SecuredChild` | tenant mode; a query filter (`ISpoQueryFilter`, the query-filter seam) that restricts items to `Value >= 10` and children to `Value >= 0` for reads and updates; field access (`ISpoFieldAccess`) that withholds `SecuredItem.Secret` |

The secured mode uses the seams of the core, not the security package. EF Core mirrors each mode with the same columns and a
global query filter (the tenant or the active companies as a shadow property, the same value filters); Dapper and the hand-written
baseline carry the same restriction in their SQL. Every value is a parameter.

**Columns.** Every side reads the columns Frelis SPO reads: all columns of the row, `CreatedBy`, `ModifiedBy` and the scope column
(`CompanyId`, `TenantId`) among them; the withheld `SecuredItem.Secret` is read by none. The lists of Dapper and the hand-written baseline
are in `LobSql`, and `tests/Frelis.SPO.Tests.Benchmarks` compares them and EF Core's statements with Frelis SPO's. The Dapper reads of the
five standard scenarios and their `HandWritten` read the same columns of `benchmark_items`.

**Earlier numbers had an unequal column count.** Until this change EF Core did not read `CreatedBy` and `ModifiedBy` in the
line-of-business scenarios, Dapper and the hand-written baseline did not read them or the scope column, and Dapper's include read only
`Id` and `Name` of an owner and no audit columns of a child. The Dapper and hand-written reads of the standard scenarios also left out
`CreatedBy` and `ModifiedBy`. Line-of-business numbers and Dapper or hand-written ratios measured before it favor those sides and are not
comparable with later ones. Writes still differ: in company and secured mode Frelis SPO stores the user's name in `CreatedBy` and
`ModifiedBy`, which EF Core and Dapper leave empty.

**Scenarios.** Each one is a class with the methods `Frelis SPO` (the baseline), `EFCore` and `Dapper`, a new ObjectSpace, context or
connection per call, and the `Mode` and `Provider` parameters. The data is 1 000 items (values 0 to 999) and 10 owners with 10 children each.

| Class | One call |
|---|---|
| `LobGetByKeyBenchmarks` | get the item with value 500 by key; also `HandWritten`, see below |
| `LobListBenchmarks` | a list of 100 items (`Value >= 100 and < 200`), tracked |
| `LobReadOnlyListBenchmarks` | the same list read-only: no identity map, no tracking (`ReadOnly()`, `AsNoTracking`) |
| `LobPageBenchmarks` | filter `Value >= 10`, order by `Value`, skip 490, take 20 (the page starts at value 500) |
| `LobIncludeBenchmarks` | 10 owners with their 10 children each, loaded with `Include` (EF Core: `Include`, Dapper: two queries grouped in memory) |
| `LobCommitOneBenchmarks` | load one object, change one field, commit |
| `LobCommitTenBenchmarks` | create 10 objects, commit |

Before the first measurement every method of a scenario runs once and its result is checked (a row count, the value of the first row,
the description read back after a commit, the item count after ten inserts), for Frelis SPO, EF Core and Dapper alike. A scenario that
reads or writes the wrong thing stops the run instead of producing a number.

**The hand-written baseline.** `HandWritten` in the get-by-key scenario is plain ADO.NET (`HandWrittenBaseline.cs`): a new connection and
command per call, parameters, ordinal reads, the same SQL shape as Frelis SPO's statement. The gate script shows Frelis SPO / HandWritten
for it; the target is at most 2. The ratio is read from the gated run (`gate_compare.py compare --hand-written-limit 2` fails a
gated run above it). The existing `GetByKeyBenchmarks` has the same method, for the plain table. The other baselines stay in the
[comparison suite](../benchmarks/Comparison.slnx).

**PostgreSQL (report only).** With `FRANKENSPO_PG` set to a connection string for a server, the same classes also run on
PostgreSQL (the `Provider` parameter): each case creates its own schema, seeds it through Frelis SPO and drops it afterwards. Only the
`Frelis SPO` method runs there (EF Core and Dapper on PostgreSQL are measured by the comparison suite), and the script reports the
table without failing: `gate_compare.py compare --scenarios lob --report-only`. No connection string is committed, printed or put in a report.
The PostgreSQL cases use a layer-owned pool through `UsePostgreSql(connectionString)`. Warm-up and the measured calls share
one factory, so the keyed statement can be prepared on a physical connection and reused across ObjectSpaces.
The [December 5 baseline](../benchmarks/baseline/main-3399edc.md) used a supplied Npgsql data source with no preparation
defaults in the harness. A same-runner comparison is needed to measure how much this configuration contributed to the
recorded latency.

**SQL Server (report only).** With `FRANKENSPO_MSSQL` set to a connection string whose login may create databases, the same
classes also run on SQL Server: each case creates a database of its own, seeds it through Frelis SPO and drops it afterwards. As on
PostgreSQL only the `Frelis SPO` method runs and the table is reported, never gated; without the variable the cases are filtered out, so a
runner that does not name a server does not run them. The models of the three modes activate on SQL Server; the scenarios themselves were
written without a server at hand and have not run yet.

**In the gate.** The workflow runs these classes in the same job as the five standard ones. The five stay gated; the `Lob*` classes are
reported (`--scenarios lob --report-only`, a second table in the job summary) until the speed cards have brought every mode ahead of EF
Core, and are then gated by switching the compare step to `--scenarios all`. To check a change before it reaches CI, run the
commands below locally.

```bash
dotnet build benchmarks/Frelis.SPO.Benchmarks -c Release
dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release --no-build -- \
  --filter '*Lob*Benchmarks*' --job short --exporters json --artifacts out/lob
python3 benchmarks/tools/gate_compare.py compare --first out/lob --scenarios lob --report-only --title "Line of business"
# a quick check that every scenario runs and its checks pass (the times of a dry job mean nothing):
dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release --no-build -- --filter '*Lob*Benchmarks*' --job dry
# PostgreSQL, report only:
FRANKENSPO_PG="<connection string>" dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release --no-build -- \
  --filter '*Lob*Benchmarks*' --job short --exporters json --artifacts out/lob-pg
python3 benchmarks/tools/gate_compare.py compare --first out/lob-pg --scenarios lob --report-only --title "Line of business, PostgreSQL"
# PostgreSQL get by key only. Set FRANKENSPO_PG to the direct connection string, with no preparation overrides.
dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release --no-build -- \
  --filter '*LobGetByKeyBenchmarks.FrankenSPO*PostgreSql*' --job short --exporters json --artifacts out/lob-pg-key
# Run the same case on the same runner and server with preparation disabled.
FRANKENSPO_PG="${FRANKENSPO_PG};Max Auto Prepare=0" dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release --no-build -- \
  --filter '*LobGetByKeyBenchmarks.FrankenSPO*PostgreSql*' --job short --exporters json --artifacts out/lob-pg-key-unprepared
# SQL Server, report only:
FRANKENSPO_MSSQL="<connection string>" dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release --no-build -- \
  --filter '*Lob*Benchmarks*' --job short --exporters json --artifacts out/lob-mssql
python3 benchmarks/tools/gate_compare.py compare --first out/lob-mssql --scenarios lob --report-only --title "Line of business, SQL Server"
```

**Baseline.** The recorded "before" of the speed cards is a summary in `benchmarks/baseline/`, taken on the test server with hardware,
operating system, .NET and package versions in its header (see the README there). None is committed yet.

---

## Large models (PERF-01)

How long a full schema of several hundred entities costs: building the model, the first `OpenObjectSpace` with `CreateOrCheck`
on an empty database (every table, index and foreign key is created), and `CheckOnly` on an existing database.

**Model.** `benchmarks/Frelis.SPO.Benchmarks/LargeModel` holds 600 entities (`Entity000` to `Entity599`) and two modules,
`Large600Module` and `Large300Module` (the first 300). Each entity has 5 to 30 fields (10,482 fields in all, 17.5 on average)
of mixed types (integers, `long`, `string`, `decimal`, `bool`, `DateTime`, `DateTimeOffset`, `Guid`, `double`, `DateOnly`,
`TimeOnly`, an enum; about a quarter nullable), and every 20 entities share a table prefix (`g00_` to `g29_`). The source is
generated, deterministically, by `benchmarks/tools/generate_large_models.py`; regenerate it instead of editing it.

**Environment:** AMD Ryzen 7 4800H with Radeon Graphics (CPU only); .NET 10.0.14; BenchmarkDotNet 0.15.8, `ShortRun` job
(3 iterations, 3 warm-ups, one invocation per iteration). The short job is for a quick, indicative run, so the error columns
are wide; the medians in the run output are the more reliable figure for the first-open rows.

| Case | Entities | Mean | Error (99.9%) | StdDev |
|---|---:|---:|---:|---:|
| Build the SQLite model | 300 | 36.7 ms | 67.7 ms | 3.7 ms |
| Build the SQLite model | 600 | 16.8 ms | 14.4 ms | 0.8 ms |
| First open, `CreateOrCheck`, empty SQLite file | 300 | 160.0 ms | 592.5 ms | 32.5 ms |
| First open, `CreateOrCheck`, empty SQLite file | 600 | 348.0 ms | 4,445.9 ms | 243.7 ms |
| Open, `CheckOnly`, existing SQLite file | 300 | 27.4 ms | 126.4 ms | 6.9 ms |
| Open, `CheckOnly`, existing SQLite file | 600 | 82.7 ms | 293.4 ms | 16.1 ms |
| First open, `CreateOrCheck`, empty PostgreSQL schema | 300 | 924.9 ms | 935.7 ms | 51.3 ms |
| First open, `CreateOrCheck`, empty PostgreSQL schema | 600 | 1,843.3 ms | 1,860.0 ms | 102.0 ms |
| Open, `CheckOnly`, existing PostgreSQL schema | 300 | 88.2 ms | 195.9 ms | 10.7 ms |
| Open, `CheckOnly`, existing PostgreSQL schema | 600 | 141.0 ms | 179.5 ms | 9.8 ms |

The PostgreSQL rows ran against a local `postgres:17-alpine` container with `FRANKENSPO_PG` set; without that variable the
PostgreSQL cases are filtered out. The model-build 300-entity row is higher than the 600-entity row, which the entity count
does not explain; it ran first and is most likely warm-up noise, so read both build rows as "tens of milliseconds".

**PostgreSQL `CheckOnly` (PERF-02).** The first PERF-01 run took 52.6 s for 300 entities, because the schema check read each
table's columns with its own `information_schema` query (one round trip and a correlated subquery per table). The check now
reads every model table in one `pg_catalog` statement, with the table names as a parameter array, and compares in memory. The
same run now takes 88 ms for 300 entities and 141 ms for 600, under the 1 s target. The statement count is tested to be
constant in the number of tables (`PostgreSqlCatalogTests`).

**PostgreSQL first open (not changed).** `CreateOrCheck` on an empty schema issues one `CREATE TABLE` per table, and each is a
round trip. That is a different pattern from the per-table read, so PERF-02 leaves it alone. A proposed follow-up is to send
the statements in fewer round trips; the first-open figure (about 0.9 s for 300 entities) is unchanged by this card.

**Source generator time.** Measured with analyzer timing (`dotnet build -p:ReportAnalyzer=true`, `--no-incremental`) on
separate projects that reference only `Frelis.SPO.Abstractions` and the generator, so the figures include nothing else:

| Project | `SpoMetadataGenerator` analyzer time | Build elapsed |
|---|---:|---:|
| No models (baseline) | 0 s | 2.7 s |
| 300 entities | 2.3 s | 13.0 s |
| 600 entities | 5.1 s | 20.1 s |

The generator's share grows roughly linearly with the entity count. Most of the elapsed time is the compiler working on the
generated source, not the generator. These are single builds, not averages.

## The statement cache

Each data layer keeps a bounded statement cache ([user guide](../site/data-layers.md#the-statement-cache)). **What is cached so far:** the SQL
text of `GetObjectByKey` on the typed row path, by shape (entity, tenant and company mode, filter pipeline, field-access mask), never by value;
a hit renders no SQL, and the conformance suites run in verify mode, which renders every hit cold and compares it. **What is not cached yet:**
simple filters and `FindObject` by statement text (their render cache is later work); a read through a query filter, a denied
field or a company-owned class is rendered as before and counted.

**What was measured** ([`main-ed6a086.md`](../benchmarks/baseline/main-ed6a086.md), get-by-key on SQLite): allocation per get in a fresh
ObjectSpace fell from 7.77 KB to 6.44 KB. The times of that run are not a result: the machine's load average was 18 to 32. No speed-up is claimed
until a run on a quiet machine. The prepared statement kept across ObjectSpaces on a pooled connection, which would remove the first-get cost, is
not built.

## How to Run

`tests/Frelis.SPO.Tests.Benchmarks` runs every benchmark once on SQLite as an ordinary test (global setup, each method, global cleanup;
no measuring) and compares the columns the EF Core context maps with the columns of `benchmark_items`, so a setup that no longer works
fails in `dotnet test` and not in a measuring run. The cases that need a server are left out.

To run the benchmark suite locally:

```bash
# Build the solution in Release mode
dotnet build FrankenSPO.slnx -c Release

# Run all benchmarks
dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release --no-build -- --filter *

# Run a specific benchmark category
dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release --no-build -- --filter *GetByKey*
dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release --no-build -- --filter *Insert*
dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release --no-build -- --filter *QueryFilter*
dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release --no-build -- --filter *Large* --job short
# PostgreSQL large-model cases run only when FRANKENSPO_PG names a server (for example, a local container):
FRANKENSPO_PG="<connection string>" dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release --no-build -- --filter *PostgreSql* --job short
dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release --no-build -- --filter *Projection*
dotnet run --project benchmarks/Frelis.SPO.Benchmarks -c Release --no-build -- --filter *Update*
```

## Rendering share of the rare statement kinds

Measured on SQLite in a transaction (`RareStatementRenderShareTests`, run with `SPO_MEASURE_RARE=1`): the time to render the statement text, against the
whole call through the connection (render, bind, run). One run on the development machine; the share is what matters.

| Kind | Render | Whole call | Share | Decision |
|------|--------|------------|-------|----------|
| Hard delete or purge by key | 2.1 us | about 52 us | 4 % | not cached |
| Link row insert | 4.0 us | about 52 us | 8 % | not cached |
| Link row delete | 2.1 us | about 52 us | 4 % | not cached |
| Number counter (`TakeNumbers`) | 4.9 us | 127 us | 4 % | not cached |
| Lock read | 7.5 us | 42 us | 18 % | not cached, see below |

Restore is an update through the typed row plans, which are cached already. A lock read is above the 10 % line only on SQLite, where it is the plain keyed
read (SQLite has no row locks); on PostgreSQL and SQL Server it also runs a savepoint and a lock-wait statement and goes to a server, so its share is far
smaller. It is not cached until a server measurement says otherwise.
