# Raw SQL

<!-- spo-feature: raw_sql_read -->
Since `0.1.0-alpha.3`

> **Alpha API.** This page shows `main`: raw SQL reads are not in `0.1.0-alpha.2` or any earlier build. They are experimental: their shape may still change before the first preview.

Frelis SPO lets you run your own `SELECT` or `WITH` statement through `ISpoObjectSpace.SqlQuery<T>` when LINQ cannot express a report or database-specific query. Results are plain, untracked objects or scalars — never tracked entities, never saved back, and with no lifecycle hooks.

## Order of choices: LINQ, a view, then raw SQL

1. **LINQ (`space.Query<T>()`)** first: type-safe, provider-portable, and automatically runs through tenant mode, company mode, soft delete, global filters, query filters and field access.
2. **A mapped view** (planned) next, once available, for reusable read-only projections.
3. **Raw SQL (`SqlQuery<T>`)** last, when you need window functions, CTEs, database-specific reporting SQL, or queries outside the LINQ subset.

## The trust boundary

Raw SQL is an explicit trust boundary: **the SQL text is yours, every value is a parameter, and every identifier goes through `SpoSql`.**

- Use the interpolated overload `space.SqlQuery<T>($"...")` (`SpoSqlInterpolatedStringHandler`): every `{value}` hole becomes a typed database parameter (lists expand to one parameter per item; an empty list matches nothing). Format specifiers and alignment inside a hole throw `ArgumentException`.
- Or use the named-parameter overload `space.SqlQuery<T>(sql, SpoSqlParameters)` with `@name` placeholders outside literals and comments; a missing or unused parameter throws `SPO1179`.
- Identifiers enter SQL only via `SpoSql.Identifier(name)`, `SpoSql.Table<T>()` and `SpoSql.Column<T>(x => x.Prop)`.
- **Build-time analyzer (`SPO0077`):** `RawSqlStringAnalyzer` warns whenever a `string` SQL argument to `SqlQuery` is built by string concatenation with a non-constant, `string.Format`, `string.Concat`, or an interpolated string converted to `string`.

### Three wrong examples and their right forms

```csharp
// WRONG 1: interpolating into a plain string (warns SPO0077; SQL injection!)
string sql = $"SELECT \"Id\" FROM \"Order\" WHERE \"Code\" = '{code}'";
var bad1 = space.SqlQuery<int>(sql, SpoSqlParameters.Empty).ToList();

// RIGHT 1: pass the interpolated string directly to SqlQuery<T>
var ok1 = space.SqlQuery<int>($"SELECT {SpoSql.Column<Order>(o => o.Id)} FROM {SpoSql.Table<Order>()} WHERE {SpoSql.Column<Order>(o => o.Code)} = {code}").ToList();

// WRONG 2: concatenating a dynamic table or column name (warns SPO0077)
var bad2 = space.SqlQuery<int>("SELECT \"" + col + "\" FROM \"Order\"", SpoSqlParameters.Empty).ToList();

// RIGHT 2: validated identifier via SpoSql.Identifier or model metadata
var ok2 = space.SqlQuery<int>($"SELECT {SpoSql.Identifier(col)} FROM {SpoSql.Table<Order>()}").ToList();

// WRONG 3: building an IN (...) list by string.Join (warns SPO0077)
var bad3 = space.SqlQuery<int>("SELECT \"Id\" FROM \"Order\" WHERE \"Id\" IN (" + string.Join(",", ids) + ")", SpoSqlParameters.Empty).ToList();

// RIGHT 3: pass the collection directly as an interpolated hole
var ok3 = space.SqlQuery<int>($"SELECT {SpoSql.Column<Order>(o => o.Id)} FROM {SpoSql.Table<Order>()} WHERE {SpoSql.Column<Order>(o => o.Id)} IN ({ids})").ToList();
```

## Result types (`[SpoSqlResult]`) and scalars

Mark a top-level, non-generic, non-abstract `partial` record or class with `[SpoSqlResult]` to generate a reflection-free reader (build errors `SPO0074`–`SPO0076` for invalid shapes):

```csharp
[SpoSqlResult]
public partial record OpenItem(string Number, DateOnly Due, int Lines);

var items = await space.SqlQuery<OpenItem>($"""
    SELECT o."Number", o."Due", COUNT(l."Id") AS "Lines"
    FROM {SpoSql.Table<Order>()} o
    JOIN {SpoSql.Table<OrderLine>()} l ON l."Order" = o."Id"
    WHERE o."Status" = {status}
    GROUP BY o."Number", o."Due"
    """).ToListAsync(cancellationToken);
```

- **Strict matching:** members (single public constructor parameters or public settable properties) are matched to result columns by name, case-insensitively, without applying the model's naming convention. A member without a column, an extra column without a member, a `NULL` for a non-nullable member, or an entity class used as `T` fails with `SPO1181` (never echoing values).
- **Scalars:** `bool`, `int`, `long`, `double`, `decimal`, `string`, `Guid`, `DateOnly`, `TimeOnly`, `DateTime`, `DateTimeOffset`, `byte[]` and their nullable forms; the query must return exactly one column (`SPO1181` otherwise).
- **Strict member types:** a `decimal` member never silently accepts a floating-point (`double`/`float`) column — it fails with `SPO1181` naming the member and incoming type.
- Terminals on `ISpoSqlQuery<T>`: `ToList` / `ToListAsync`, `FirstOrDefault` / `FirstOrDefaultAsync`, `AsAsyncEnumerable` (currently buffers rows before yielding).

## Read-only enforcement per provider

The **database** is the security boundary; the keyword guard is only a first line of defense:

| Provider | Database enforcement | Notes |
|---|---|---|
| **SQLite** | `PRAGMA query_only = ON` around the read (restored afterwards, even on failure) | The database refuses any write. |
| **PostgreSQL** | Read-only transaction (`SET TRANSACTION READ ONLY`), or inside an open block a subtransaction with `transaction_read_only = on` that is rolled back after the read | Refuses writable CTEs, `SELECT … INTO`, `nextval`, and rolls back `set_config`. **Caveat:** session advisory locks (`pg_advisory_lock`) are not blocked by read-only transactions and are not undone by rollback — never run untrusted SQL text. |
| **SQL Server** | None (SQL Server has no read-only transaction mode) | Raw reads are refused (`SPO1180`) unless the call sets `SpoSqlOptions.AcceptNotEnforcedReadOnly = true`; then only the keyword guard applies, and "read-only" is a convention you vouch for: where it matters, run such reads with a login that has no write rights. |

**Keyword guard (`SPO1180`):** permits a single `SELECT` or `WITH` statement; refuses writes, a second statement after `;`, `INTO`, PostgreSQL dollar-quoted strings, `E'…'` strings, backticks, and nested or unterminated comments, literals or identifiers.

## Tenant mode, company mode, filters and soft delete

Raw SQL bypasses Frelis SPO's filter pipeline:

- **Soft delete:** raw reads **see soft-deleted rows** (`IsDeleted = true`). Filter `IsDeleted` yourself when needed. Built-in soft delete alone does not require `AcceptUnfiltered`.
- **Tenant mode and company mode:** a raw read on an ordinary ObjectSpace is refused (`SPO1180`). Only a **system ObjectSpace** bound to a tenant (`CreateSystemObjectSpace(reason, SpoTenantScope.ForTenant(tenantId))`) may run a raw read, and only with `new SpoSqlOptions { AcceptUnfiltered = true, Reason = "..." }`.
- **Registered query filters, named global filters, field access:** any ObjectSpace must pass `AcceptUnfiltered = true` and a non-empty `Reason` (`SPO1180` otherwise). An accepted unfiltered read emits a trace warning (`SpoTraceEvent.RawUnfiltered`) with the reason and a hash of the SQL text (never SQL text or values).
- **`Tables`:** `SpoSqlOptions.Tables` lets you declare which entity classes the query reads for telemetry/observers; Frelis SPO does not parse the SQL to infer tables.

## Stored formats in raw SQL

Raw SQL sees the **database's stored representation**, not CLR conversions. Arithmetic or comparisons in raw SQL can produce wrong results if you assume a different stored format:

| CLR type | SQLite | PostgreSQL | SQL Server |
|---|---|---|---|
| `decimal` | `TEXT` (default) or scaled `INTEGER` (`ScaledInteger`) | `numeric(p, s)` | `decimal(p, s)` |
| `Guid` | `TEXT` (default) or `BLOB` | `uuid` | `uniqueidentifier` (byte-ordered for UUIDv7) |
| `DateTime` | `TEXT` (UTC ISO-8601) or `INTEGER` ticks | `timestamptz` | `datetime2(6)` |
| `DateTimeOffset` | `TEXT` (UTC) | `timestamptz` | `datetime2(6)` |
| `DateOnly` / `TimeOnly` | `TEXT` | `date` / `time` | `date` / `time(6)` |
| `enum` | `INTEGER` or `TEXT` (per format) | `integer` or `text` | `int` or `nvarchar(128)` |

For example, `SUM(Amount)` in raw SQLite SQL over a `TEXT` decimal column converts to floating-point `REAL` and loses precision — and a `decimal` result member rejects `double` with `SPO1181`.

## Raw SQL writes (`ExecuteSql` / `ExecuteSqlAsync`)

`ISpoObjectSpace.ExecuteSql` and `ExecuteSqlAsync` run a single raw write statement and return the number of affected rows (interpolated handler or `(string, SpoSqlParameters)` overload, with optional `SpoSqlWriteOptions`):

```csharp
int affected = await space.ExecuteSqlAsync(
    $"UPDATE {SpoSql.Table<Order>()} SET {SpoSql.Identifier("Status")} = {newStatus} WHERE {SpoSql.Column<Order>(o => o.Id)} = {id}",
    new SpoSqlWriteOptions { AcceptUnfiltered = true, Reason = "Backfill order status", Tables = [typeof(Order)] },
    cancellationToken);
```

- **One DML statement only (`SPO1180`):** the text must be a single `INSERT`, `UPDATE`, `DELETE`, `MERGE`, `REPLACE` or `WITH` statement. A second statement after `;` and any schema or control keyword (`CREATE`, `ALTER`, `DROP`, `TRUNCATE`, `EXEC`, `EXECUTE`, `GRANT`, `REVOKE`, `ATTACH`, `PRAGMA`) outside literals, comments and quoted identifiers are refused — migrations own schema changes.
- **Column lists:** in `UPDATE ... SET` and `INSERT INTO ... (...)`, use `SpoSql.Identifier("ColumnName")` rather than `SpoSql.Column<T>(...)` (which renders a table-qualified name that SQLite and PostgreSQL refuse in target column lists).
- **Refusal matrix (`SPO1180`):** same rules as raw reads (tenant/company mode requires a tenant-bound system ObjectSpace + `AcceptUnfiltered` + `Reason`; query filters, global filters and field access require `AcceptUnfiltered` + `Reason`), **plus** any registered `ISpoWriteGate` requires `AcceptUnfiltered` and a `Reason` because a raw statement has no objects for the gate to inspect. Soft-deleted rows are reachable; built-in soft delete alone does not trigger a refusal.
- **Execution semantics:** runs immediately (inside an open transaction block behind a savepoint, or in its own transaction otherwise), never in `CommitChanges` and never retried. Stamps no `Version` or `ModifiedAt`/`ModifiedBy`, runs no hooks, and refreshes no tracked objects.
- **`Tables` and security-change notice:** `SpoSqlWriteOptions.Tables` declares the entity classes the statement writes (Frelis SPO does not parse the SQL). When `affected > 0` and any listed class is marked `[SpoSecurityRelevant]`, registered `ISpoSecurityChangeSink` instances are notified.
- **Audit (`SPO1383`):** a raw write cannot write the per-row entries a commit writes. When a class named in `Tables` (or a class below it) is at audit level `Changes` or higher, the call needs `AcceptUnaudited = true` and a `Reason`, and then writes **one `RawWrite` audit entry** in the statement's own transaction (in the open block, behind the same savepoint): the tables, the rows affected, a hash of the statement text (holes as `?`) and the reason, never a value or a key. The change and the entry stand or fall together. Without `AcceptUnaudited`, without a `Reason`, or with no `Tables` on a model that has any such class (the statement could change any table), the call is refused before any SQL. Even with acceptance, `GetStateAt` reports every field of a class whose table a later `RawWrite` named as unknown (`"raw-write"`), and `Revert` across one is refused (`SPO1389`), forced or not. `AuditReason` and the correlation id of the ObjectSpace are not used: the entry takes the `Reason` of the options. Prefer `CommitChanges` or a bulk call for audited rows.
  ```csharp
  space.ExecuteSql($"UPDATE {SpoSql.Table<Stock>()} SET {SpoSql.Identifier("Reserved")} = {0}",
      new SpoSqlWriteOptions { Tables = [typeof(Stock)], AcceptUnaudited = true, Reason = "nightly reset, ticket 4711" });
  ```
- **Build-time analyzer (`SPO0077`):** `RawSqlStringAnalyzer` warns on dynamically concatenated/formatted `string` SQL passed to `ExecuteSql` / `ExecuteSqlAsync` just as for `SqlQuery`.

Source: `RawSqlQueryTests`, `RawSqlResultTests`, `RawSqlGuardTests`, `RawSqlInjectionTests`, `RawSqlWriteTests`, `SqlResultGenerationTests`, `RawSqlStringAnalyzerTests` (run on SQLite, PostgreSQL and SQL Server).
