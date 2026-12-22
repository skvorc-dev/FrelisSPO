# Comparison Benchmarks — Method and Fairness Rules

This document defines the rules, schema, scenarios, licence audit, and verification gate for the isolated comparison benchmark solution (`benchmarks/Comparison.slnx`). No benchmark numbers are published here; this file specifies how every subject is configured, verified, and timed across SQLite, PostgreSQL, and SQL Server so published runs are reproducible and fair.

## Isolation

- The comparison suite lives in its own solution (`benchmarks/Comparison.slnx`) and directory (`benchmarks/comparison/`) with its own `Directory.Build.props`, `Directory.Packages.props`, `packages.lock.json` files, and `THIRD-PARTY-NOTICES.md`.
- `FrankenSPO.slnx` and the repository root `Directory.Packages.props` never reference any project under `benchmarks/comparison/` or any comparison-only NuGet package. This invariant is enforced by `scripts/validate_repository.py`.

## Fairness Rules

Every subject in `benchmarks/Comparison.slnx` must obey these rules:

1. **Same schema, data, connection, and pooling:** Every subject runs against the exact same tables (`comp_orders`, `comp_order_lines`), column types, indexes, deterministic seed rows, and database settings on each provider (`SQLite`: `WAL`, `synchronous = NORMAL`, `foreign_keys = ON`, `busy_timeout = 5000` for temp-file mode and `foreign_keys = ON` for shared-cache `:memory:` mode; `PostgreSQL`: `Npgsql` pooled connections against the same schema; `SQL Server`: `Microsoft.Data.SqlClient` pooled connections against the same schema).
2. **Correctness check before timing:** Before any timing run starts, `CorrectnessCheck` compares every subject's returned rows and post-write database state against the hand-written `AdoNetSubject` baseline across every scenario the subject claims to support on the active provider. A subject that fails correctness is never timed.
3. **Warm-up:** Before each timing, the same operation runs once, unmeasured, on the same instance of the library; after a write the seed rows are put back, and a long-lived unit of work is renewed. So the first use (model, schema check, first connection, first translation) is not counted. `ColdStart` has no warm-up, because it measures exactly that first use.
4. **Pinned versions:** Every comparison library version is pinned in `benchmarks/comparison/Directory.Packages.props` and locked in `packages.lock.json`.
5. **Randomized run order:** Subjects are shuffled before each scenario's timing pass to prevent thermal, cache, or ordering bias.
6. **Multiple runs, median + spread:** Timing runs execute at least 3 measured iterations and report median alongside spread (IQR and min–max) and managed memory allocations.
7. **No unfair result caches:** Second-level or cross-session result caches are disabled. Identity maps within a single unit of work are allowed only when explicitly labeled as `LongLived` / `Tracked`.
8. **Tracked vs untracked labeled separately:** Where a library offers both tracked and untracked reads (for example Frelis SPO `ReadOnly()`, EF Core `AsNoTracking()`, and NHibernate `IStatelessSession`), both modes are registered and labeled separately (`Tracked` vs `Untracked`).
9. **Short-lived vs long-lived unit of work:** Where a library has a unit of work, both `ShortLived` (fresh unit of work per operation) and `LongLived` (reused unit of work) are measured and labeled separately.
10. **Honest "not available":** A scenario or provider a library does not support is recorded in `IComparisonSubject.UnsupportedReasons` / `IComparisonSubject.UnsupportedProviders` and reported as `not available`, never faked with a slow workaround.
11. **Idiomatic patterns linked to official docs:** Each subject follows the library's documented recommended pattern and links the official documentation page in its source file and below.

## Scenarios

| Scenario | Description |
| --- | --- |
| `GetByKeyHit` | Read one order by primary key (`id = 500`). |
| `GetByKeyMiss` | Attempt to read a non-existent primary key (`id = 999999`), returning `null`. |
| `List1`, `List10`, `List100`, `List1000` | Read the first `N` orders ordered by `id`. |
| `Projection` | Project `(Id, Name, Amount)` for `category = 'Beta'`, ordered by `id` (200 rows). |
| `FilterOrderPage` | Filter `category = 'Alpha' AND amount >= 200`, order by `amount DESC, id ASC`, `Skip(10).Take(20)`. |
| `Include10x10` | Load the first 10 orders (`id <= 10`) together with their 10 child lines each (100 child rows). |
| `Insert1`, `Insert100`, `Insert1000` | Insert `N` new orders (`id >= 10001`) in one transaction / unit of work and commit. |
| `Update1` | Update order `id = 500` (`name` and `amount`) and commit. |
| `Update100` | Load and update orders `id = 1..100` (`amount += 5`) in one transaction / unit of work and commit. |
| `Delete100` | Delete orders `id = 901..1000` in one transaction / unit of work and commit. |
| `ColdStart` | Build the library's model/options from scratch, open the first connection/session, and execute `GetByKeyHit`. |

## Subjects

| Subject ID | Library | Lifecycle | Tracking | Version | Official Docs | Not Available |
| --- | --- | --- | --- | --- | --- | --- |
| `adonet` | ADO.NET (`Microsoft.Data.Sqlite`, `Npgsql`, `Microsoft.Data.SqlClient`) | Stateless | Untracked | `10.0.15` / `10.0.3` / `7.1.2` | [Microsoft.Data.Sqlite](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/) | None (reference baseline) |
| `frankenspo-short-tracked` | Frelis SPO | ShortLived | Tracked | `project` | [Frelis SPO Overview](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/architecture/OVERVIEW.md) | None |
| `frankenspo-short-readonly` | Frelis SPO | ShortLived | Untracked (`ReadOnly()`) | `project` | [Frelis SPO Overview](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/architecture/OVERVIEW.md) | Write scenarios (`Insert*`, `Update*`, `Delete100`) |
| `frankenspo-long-tracked` | Frelis SPO | LongLived | Tracked | `project` | [Frelis SPO Overview](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/architecture/OVERVIEW.md) | `ColdStart` |
| `efcore-short-tracked` | EF Core | ShortLived | Tracked | `10.0.15` | [EF Core Efficient Querying](https://learn.microsoft.com/en-us/ef/core/performance/efficient-querying) | None |
| `efcore-short-notracking` | EF Core | ShortLived | Untracked (`AsNoTracking()`) | `10.0.15` | [EF Core Efficient Querying](https://learn.microsoft.com/en-us/ef/core/performance/efficient-querying) | Write scenarios (`Insert*`, `Update*`, `Delete100`) |
| `efcore-long-tracked` | EF Core | LongLived | Tracked | `10.0.15` | [EF Core Efficient Querying](https://learn.microsoft.com/en-us/ef/core/performance/efficient-querying) | `ColdStart` |
| `dapper` | Dapper | Stateless | Untracked | `2.1.89` | [Dapper README](https://github.com/DapperLib/Dapper#readme) | `Include10x10` (micro-ORM without navigation-graph Include) |
| `linq2db` | linq2db | Stateless | Untracked | `6.6.0` | [linq2db Getting Started](https://linq2db.github.io/articles/get-started/index.html) | None |
| `nhibernate-short-tracked` | NHibernate | ShortLived | Tracked (`ISession`) | `5.7.1` | [NHibernate Reference](https://nhibernate.info/doc/nhibernate-reference/index.html) | None |
| `nhibernate-short-stateless` | NHibernate | ShortLived | Untracked (`IStatelessSession`) | `5.7.1` | [NHibernate Reference](https://nhibernate.info/doc/nhibernate-reference/index.html) | `Include10x10` (stateless session ignores collections by design); write scenarios |
| `nhibernate-long-tracked` | NHibernate | LongLived | Tracked (`ISession`) | `5.7.1` | [NHibernate Reference](https://nhibernate.info/doc/nhibernate-reference/index.html) | `ColdStart` |
| `repodb` | RepoDB | Stateless | Untracked | `1.17.0` | [RepoDB SQLite Getting Started](https://repodb.net/tutorial/get-started-sqlite) | `Include10x10` (hybrid micro-ORM without navigation-graph Include) |
| `freesql` | FreeSql | Stateless | Untracked | `3.5.312` | [FreeSql Getting Started](https://freesql.net/guide/getting-started.html) | None |
| `sqlsugar` | SqlSugar | Stateless | Untracked | `5.1.4.221` | [SqlSugar Documentation](https://www.donet5.com/Home/Doc) | None |
| `npoco` | NPoco | Stateless | Untracked | `6.5.0` | [NPoco Wiki](https://github.com/schotime/NPoco/wiki) | None |

## Licence Check (Benchmark Publication Clauses)

Every compared library and database driver was audited for benchmark publication restrictions (DeWitt-style clauses):

| Product | Package(s) | Licence | Licence Link | Benchmark Publication Clause |
| --- | --- | --- | --- | --- |
| Frelis SPO | `Frelis.SPO.*` | MIT | [LICENSE](https://github.com/skvorc-dev/FrelisSPO/blob/main/LICENSE) | No such clause (standard MIT grant: permission to use, copy, modify, merge, publish, distribute). |
| ADO.NET drivers | `Microsoft.Data.Sqlite.Core` (`10.0.16`), `Npgsql` (`10.0.3`), `Microsoft.Data.SqlClient` (`7.1.2`) | MIT / PostgreSQL / MIT | [efcore LICENSE.txt](https://github.com/dotnet/efcore/blob/main/LICENSE.txt), [npgsql LICENSE.txt](https://github.com/npgsql/npgsql/blob/main/LICENSE.txt), [SqlClient LICENSE.txt](https://github.com/dotnet/SqlClient/blob/main/LICENSE.txt) | No such clause (standard MIT and PostgreSQL licence grants). |
| EF Core | `Microsoft.EntityFrameworkCore.Sqlite` (`10.0.15`), `Npgsql.EntityFrameworkCore.PostgreSQL` (`10.0.3`), `Microsoft.EntityFrameworkCore.SqlServer` (`10.0.15`) | MIT | [dotnet/efcore LICENSE.txt](https://github.com/dotnet/efcore/blob/main/LICENSE.txt), [efcore.pg LICENSE.txt](https://github.com/npgsql/efcore.pg/blob/main/LICENSE.txt) | No such clause (standard MIT grant: *"without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute"*). |
| Dapper | `Dapper` (`2.1.89`) | Apache-2.0 | [DapperLib/Dapper License.txt](https://github.com/DapperLib/Dapper/blob/main/License.txt) | No such clause (standard Apache License, Version 2.0 text). |
| linq2db | `linq2db` (`6.6.0`) | MIT | [linq2db/linq2db MIT-LICENSE.txt](https://github.com/linq2db/linq2db/blob/master/MIT-LICENSE.txt) | No such clause (standard MIT grant). |
| NHibernate | `NHibernate` (`5.7.1`) | LGPL-2.1-only | [nhibernate/nhibernate-core LICENSE.txt](https://github.com/nhibernate/nhibernate-core/blob/master/LICENSE.txt) | No such clause (standard GNU Lesser General Public License v2.1 text). |
| RepoDB | `RepoDb` (`1.17.0`), `RepoDb.Sqlite.Microsoft` (`1.17.0`), `RepoDb.PostgreSql` (`1.17.0`), `RepoDb.SqlServer` (`1.17.0`) | Apache-2.0 | [mikependon/RepoDB LICENSE.txt](https://github.com/mikependon/RepoDB/blob/main/LICENSE.txt) | No such clause (standard Apache License, Version 2.0 text). |
| FreeSql | `FreeSql` (`3.5.312`), `FreeSql.Provider.SqliteCore` (`3.5.312`), `FreeSql.Provider.PostgreSQL` (`3.5.312`), `FreeSql.Provider.SqlServer` (`3.5.312`) | MIT | [dotnetcore/FreeSql LICENSE](https://github.com/dotnetcore/FreeSql/blob/master/LICENSE) | No such clause (standard MIT grant). |
| SqlSugar | `SqlSugarCore` (`5.1.4.221`) | Apache-2.0 | [DotNetNext/SqlSugar LICENSE](https://github.com/DotNetNext/SqlSugar/blob/master/LICENSE) | No such clause (standard Apache License, Version 2.0 text). |
| NPoco | `NPoco` (`6.5.0`) | Apache-2.0 | [schotime/NPoco LICENSE](https://github.com/schotime/NPoco/blob/master/LICENSE) | No such clause (standard Apache License, Version 2.0 text). |

## Per-Product Setup Notes

- **Frelis SPO:** Maps the inherited `Id` property to the shared fixture column `id` explicitly through `UseBaseObject`, including on PostgreSQL where quoted identifiers are case-sensitive. All subjects continue to use the same schema and connection pooling settings.

- **linq2db (`6.6.0`):** Uses `DataOptions().UseConnectionString(providerName, connectionString)` (`ProviderName.SQLiteMS`, `ProviderName.PostgreSQL`, or `ProviderName.SqlServer2022`) with a lightweight `DataConnection` subclass and attribute mappings (`[Table]`, `[Column]`, `[PrimaryKey]`, `[Association]`). Eager loading uses `LoadWith(o => o.Lines)`. No unit-of-work change tracker exists, so it is registered as `Stateless` / `Untracked`. Docs: [linq2db Getting Started](https://linq2db.github.io/articles/get-started/index.html).
- **NHibernate (`5.7.1`):** Uses `MappingByCode` (`ClassMapping<T>`, `Generators.Assigned`) with `SQLiteDialect` + `MicrosoftDataSqliteDriver` on SQLite, `PostgreSQL83Dialect` + `NpgsqlDriver` on PostgreSQL, and `MsSql2012Dialect` + `MicrosoftDataSqlClientDriver` on SQL Server, `KeywordsAutoImport = Hbm2DDLKeyWords.None`, and a single shared `ISessionFactory` per database target (rebuilt from scratch in `ColdStart`). Measured in three configurations: short-lived stateful `ISession` (`Tracked`), short-lived `IStatelessSession` (`Untracked` reads), and long-lived stateful `ISession` (`Tracked`). `IStatelessSession` reports `Include10x10` as `not available` because NHibernate stateless sessions do not fetch collections by design. Docs: [NHibernate Reference](https://nhibernate.info/doc/nhibernate-reference/index.html).
- **RepoDB (`1.17.0`):** Bootstrapped with `GlobalConfiguration.Setup().UseSqlite().UsePostgreSql().UseSqlServer()`, using `[Map]` and `[Primary]` attributes over the provider's `DbConnection`. Uses `Query<T>`, `Update`, `UpdateAll`, `Delete`, `ExecuteQuery<T>` (for `List`, `Projection`, and non-page-aligned `FilterOrderPage`), and `ExecuteNonQuery` for assigned-key inserts. Reports `Include10x10` as `not available` because RepoDB has no navigation-graph `Include`. Docs: [RepoDB SQLite Getting Started](https://repodb.net/tutorial/get-started-sqlite).
- **FreeSql (`3.5.312`):** Uses `FreeSql.Provider.SqliteCore`, `FreeSql.Provider.PostgreSQL`, and `FreeSql.Provider.SqlServer` with `UseAutoSyncStructure(false)` and attribute mappings (`[Table]`, `[Column]`, `[Navigate]`). Eager loading uses `IncludeMany(o => o.Lines)`. Docs: [FreeSql Getting Started](https://freesql.net/guide/getting-started.html).
- **SqlSugar (`5.1.4.221`):** Uses `SqlSugarCore` with `SqlSugarClient` (`DbType.Sqlite`, `DbType.PostgreSQL`, `DbType.SqlServer`), `IsAutoCloseConnection = true`, and attribute mappings (`[SugarTable]`, `[SugarColumn]`, `[Navigate]`). Eager loading uses `Includes(o => o.Lines)`. Docs: [SqlSugar Documentation](https://www.donet5.com/Home/Doc).
- **NPoco (`6.5.0`):** Uses `Database(DbConnection, DatabaseType)` (`DatabaseType.SQLite`, `DatabaseType.PostgreSQL`, `DatabaseType.SqlServer2012`) with `[TableName]`, `[PrimaryKey(AutoIncrement = false)]`, `[Column]`, and `[Reference(ReferenceType.Many, ...)]` attributes, using `FetchOneToMany<T>` for `Include10x10`. Docs: [NPoco Wiki](https://github.com/schotime/NPoco/wiki).

### SQLite file durability

The file comparison uses WAL on distinct databases for each durability level. The main table uses
`synchronous=FULL` for every subject. The second table uses `synchronous=NORMAL` and is labeled
separately. In WAL mode, NORMAL can lose recently committed transactions on power loss. The
FrankenSPO provider keeps its default FULL for the main table and uses
`SqliteProviderOptions.SynchronousMode(SqliteSynchronousMode.Normal)` only for the secondary run.
See [SQLite PRAGMA synchronous](https://www.sqlite.org/pragma.html#pragma_synchronous).

Durability is connection-scoped. The fixture configures every physical competitor connection before
its first operation, including connections opened privately by ORMs. FreeSql uses its
connection-factory entry point for the file runs, backed by the same Microsoft.Data.Sqlite pool.
The correctness run checks the live writing connection before inserts, updates and deletes. The
instrumentation is absent from timed databases. The runner writes separate raw results under
`sqlite/full` and `sqlite/normal`, and the summary uses the ADO.NET baseline from each group.
Earlier artifacts without a durability label are displayed with durability unrecorded.

Pass `--memory` to run a shared in-memory SQLite comparison on its own. For a direct run of the
comparison application, select `--sqlite-normal` to measure the secondary file mode. Running the
script with a file-based SQLite target checks and measures both modes, including when `TMPDIR` points
through a symbolic link.

## Running and Summarizing

`benchmarks/run-comparison.sh` builds `benchmarks/Comparison.slnx` in `Release`, runs the correctness gate and timing suite for the selected provider(s), and invokes `benchmarks/tools/summarize_comparison.py` to generate `summary.md` under `benchmarks/results/<yyyy-MM-dd>-<git-sha>/`:

```bash
# SQLite smoke run (no external server required):
benchmarks/run-comparison.sh --provider sqlite --mode smoke

# Correctness check only:
dotnet test benchmarks/Comparison.slnx -c Release
benchmarks/run-comparison.sh --provider sqlite --mode check

# PostgreSQL or SQL Server run (takes connection string strictly from environment variables):
export FRANKENSPO_PG_COMPARISON="..."
benchmarks/run-comparison.sh --provider postgresql --mode smoke

export FRANKENSPO_MSSQL_COMPARISON="..."
benchmarks/run-comparison.sh --provider sqlserver --mode smoke

# Summarize existing raw JSON results into Markdown tables:
python3 benchmarks/tools/summarize_comparison.py \
    --input benchmarks/results/<yyyy-MM-dd>-<git-sha> \
    --output benchmarks/results/<yyyy-MM-dd>-<git-sha>/summary.md
```
