# SQL Server port map

**Status: specified**: this is the map for building the SQL Server provider. The core is built as the map says, as own
code; no file has been adapted so far.

Which open-source sources the SQL Server provider may draw on, piece by piece, and under which rules. See also: [Providers](providers.md), [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md).

## The short answer

The SQLite and PostgreSQL providers are Frelis SPO's own code on its own SQL model, with generated typed readers and
writers; no third-party source is in the repository today. The SQL Server provider is built the same way: it follows
the shape of the PostgreSQL provider, file by file. So almost every piece below is **own code**, and the open-source
projects are **read for reference** (how they solved a SQL Server detail), not copied.

One piece is planned as **adapted source**: the list of transient SQL Server error numbers. If later work finds that
it copies more than an idea from a file named here, the file is added to the "adapted" list below and to
`THIRD-PARTY-NOTICES.md` in the same pull request.

Whole providers are never taken: they are built around their own query models and runtime reflection, which Frelis SPO
does not use (no reflection on the default path).

## Sources and licences

Licences were read from the licence file in each repository at the commit named here (local clones, 2026-11-13).

| Project | Repository | Commit | Licence | Licence file | NOTICE file |
|---|---|---|---|---|---|
| EF Core | `dotnet/efcore` | `16f8a8be5a0f60a5282dde05d438d4ed879082d3` | MIT | `LICENSE.txt` | none |
| linq2db | `linq2db/linq2db` | `0678d1dfbabadf5c83e1a029158133b4aa547946` | MIT | `MIT-LICENSE.txt` | none |
| FluentMigrator | `fluentmigrator/fluentmigrator` | `b8cd7e8f6cadad5db91bbd25400990af9d94a3ac` | Apache-2.0 | `LICENSE.txt` | none at this commit |
| DbUp | `DbUp/DbUp` | `41228ce747979fb52e1a59e3eec5823e6de869c8` | MIT | `license.txt` | none |
| RepoDB | `mikependon/RepoDB` | `96b8c2aa042c15c5b3433c9fb711fa4f1db44d8b` | Apache-2.0 | `LICENSE.txt` | none at this commit |

All five licences are compatible with Frelis SPO's MIT licence for adapted source with attribution. The database
driver, `Microsoft.Data.SqlClient` (MIT), is a package dependency of the provider, like `Npgsql`; it and its
transitive packages are listed in the notices.

DbUp's SQL Server support lives in a separate repository that was not read; only `dbup-core` is named below.

## The map

"Reference" means: read to learn a SQL Server fact or pattern; Frelis SPO's code is written from scratch on its own
model. "Adapt" means: source text is taken and reworked, under the rules of the last section.

### The core

| Piece | Built as | Reference |
|---|---|---|
| Package, provider, options, connection, transaction | Own code, after the PostgreSQL provider | none |
| Activation checks (version, engine edition, snapshot settings, compatibility level, session options) | Own code; the facts are in the SQL Server documentation (`SERVERPROPERTY`, `sys.databases`, `SESSIONPROPERTY`) | linq2db `Source/LinqToDB/Internal/DataProvider/SqlServer/SqlServerProviderDetector.cs` (version detection) |
| Database creation with collation and snapshot settings | Own code | EF Core `src/EFCore.SqlServer/Storage/Internal/SqlServerDatabaseCreator.cs` (create, then wait until the database is usable) |
| Index key sizes (900 and 1 700 bytes), bounded system columns | Own code; the limits are in the SQL Server documentation | none |
| Type map | Own code on `SpoStorageType` | EF Core `src/EFCore.SqlServer/Storage/Internal/SqlServerTypeMappingSource.cs`; linq2db `…/SqlServer/SqlServerMappingSchema.cs`; FluentMigrator `src/FluentMigrator.Runner.SqlServer/Generators/SqlServer/SqlServer2008TypeMap.cs` |
| Decimal precision and scale rules | Own code, the rules of the PostgreSQL provider | linq2db `…/SqlServer/SqlServerDecimalUtils.cs` |
| Guid byte order (the permutation between the .NET value and `uniqueidentifier`) | Own code; the comparison order of `uniqueidentifier` is in the SQL Server documentation | EF Core `src/EFCore/ValueGeneration/SequentialGuidValueGenerator.cs` (which bytes SQL Server compares first) |
| Typed row readers and writers, explicit parameter types and sizes | Own code on the generated row contracts | EF Core `…/Storage/Internal/SqlServerStringTypeMapping.cs`, `SqlServerDecimalTypeMapping.cs` (parameter size and precision so that one plan serves a statement) |
| Dialect: identifiers, parameters, paging, `LIKE` escaping, two-valued predicates | Own code in the dialect seam | linq2db `…/SqlServer/SqlServerSqlBuilder.cs`, `SqlServer2022SqlBuilder.cs`; EF Core `src/EFCore.SqlServer/Query/Internal/SqlServerQuerySqlGenerator.cs`, `…/Storage/Internal/SqlServerSqlGenerationHelper.cs` |
| List parameters through `OPENJSON` | Own code | EF Core `src/EFCore.SqlServer/Query/Internal/SqlServerQueryableMethodTranslatingExpressionVisitor.cs` (the `OPENJSON … WITH` shape for a parameter list) |
| Trailing-space equality with `DATALENGTH` | Own code; own rule | none |
| `CREATE TABLE`, named constraints, filtered unique indexes | Own code in the dialect | EF Core `src/EFCore.SqlServer/Migrations/SqlServerMigrationsSqlGenerator.cs`; FluentMigrator `…/Generators/SqlServer/SqlServer2008Generator.cs`, `SqlServer2005Generator.cs`, `SqlServer2000Column.cs` |
| Catalog queries for `CheckOnly` and the schema-change check | Own code on `sys.` catalog views | linq2db `…/SqlServer/SqlServerSchemaProvider.cs`; EF Core `src/EFCore.SqlServer/Scaffolding/Internal/SqlServerDatabaseModelFactory.cs` |
| Migration operations as DDL | Own code on `SpoMigrationOperation` | FluentMigrator `…/Generators/SqlServer/SqlServer2016Generator.cs` and its base generators; EF Core `SqlServerMigrationsSqlGenerator.cs` (dropping a default constraint before a column change) |
| Migration lock (application lock) and history table | Own code, the history table of the other providers | EF Core `src/EFCore.SqlServer/Migrations/Internal/SqlServerHistoryRepository.cs` (`sp_getapplock`); DbUp `src/dbup-core/Support/TableJournal.cs` (journal pattern) |
| Insert, update, delete, reads through the typed row path; rows affected | Own code, after the PostgreSQL provider | EF Core `src/EFCore.SqlServer/Update/Internal/SqlServerUpdateSqlGenerator.cs` (reading rows affected) |
| Constraint error numbers to typed errors (2627, 2601, 547, 515) | Own code; the numbers are in the SQL Server documentation | none |

### The rest

| Piece | Built as | Reference |
|---|---|---|
| Hierarchies, soft delete, delayed and value-type fields | Own code; nothing provider-specific beyond the dialect | none |
| Isolation levels, lock hints, lock timeout | Own code | linq2db `…/SqlServer/SqlServerSqlBuilder.cs` (table hint placement); RepoDB `src/Providers/RepoDb.SqlServer/RepoDb.SqlServer/SqlServerTableHints.cs` |
| Savepoints, doomed transactions (`XACT_STATE`), error map | Own code | none |
| **Transient error list** | **Adapt** | EF Core `src/EFCore.SqlServer/Storage/Internal/SqlServerTransientExceptionDetector.cs` (the error numbers and their comments); compared with linq2db `Source/LinqToDB/DataProvider/SqlServer/SqlServerTransientExceptionDetector.cs` |
| Sequential numbers, key rules, tenant and company mode, security locks | Own code, the mechanisms of the earlier steps | none |
| Files and protected fields (`varbinary(max)`, chunks) | Own code | none |
| Audit guard trigger | Own code | none |
| Views, streaming, export, batches | Own code | EF Core `src/EFCore.SqlServer/Update/Internal/SqlServerModificationCommandBatch.cs` (batch size and parameter limits) |
| Bulk insert through the driver's bulk copy | Own code on the typed writers | linq2db `…/SqlServer/SqlServerBulkCopy.cs`; RepoDB `src/Providers/RepoDb.SqlServer.BulkOperations/RepoDb.SqlServer.BulkOperations/SqlConnectionExtension.cs` |
| Database-generated keys, raw SQL, diagnostics | Own code | none |

Linq2db paths written with `…/SqlServer/` are under `Source/LinqToDB/Internal/DataProvider/SqlServer/`.

## Adapted files

Filled as files land. Each row is also an entry in `THIRD-PARTY-NOTICES.md`.

| Frelis SPO file | Taken from | Licence | What changed |
|---|---|---|---|
| (planned) `src/Frelis.SPO.Provider.SqlServer/Data/SqlServerTransientErrors.cs` | EF Core `SqlServerTransientExceptionDetector.cs` | MIT | The error numbers as a lookup; no dependency on EF Core types |

## Rules for every change that adapts a file

1. The original licence and copyright notice stay in the header of the adapted file, followed by a line that says the
   file was changed by the Frelis SPO contributors and what for.
2. For an Apache-2.0 source the header keeps the Apache notice and the file states its changes; if the project has a
   `NOTICE` file at the commit taken, its text is carried into `THIRD-PARTY-NOTICES.md`. (FluentMigrator and RepoDB
   have none at the commits above; adapting from a newer commit needs a new check.)
3. The commit of the source is recorded in `THIRD-PARTY-NOTICES.md` next to the file.
4. No name or logo of another project is used for a Frelis SPO package, namespace or public type.
5. Nothing is taken from a source whose licence is not compatible with MIT distribution (copyleft or commercial
   licences), and nothing from any proprietary product, its documentation samples, decompiled code or binaries.
6. Reading for reference creates no notice entry. Copying a non-trivial part of a file does: when in doubt, the change
   treats it as adapted.
7. No other ORM, micro-ORM or migration library is ever referenced as a package.
