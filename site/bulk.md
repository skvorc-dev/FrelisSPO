# Bulk update and delete

<!-- spo-feature: bulk_update_delete -->
Available since `0.1.0-alpha.3`. Current pre-release: `0.1.0-alpha.6`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

`ExecuteUpdate` and `ExecuteDelete` run a single set-based SQL statement immediately on the database. A bulk call **never** loads objects into memory, **never** refreshes tracked objects already in the ObjectSpace, **never** invokes lifecycle hooks (`OnSaving`, `OnDeleting`, `OnSavingServer`, `OnSaved`, `OnDeleted`) or `Committing`, and **never** records per-object old values. It **always** enforces tenant mode, company mode, soft delete, named global filters, registered query filters, field access, set-based write gates, version/modified/deleted stamps (no version for an update that sets only [`[SpoNotVersioned]`](transactions.md#fields-that-do-not-move-the-row-version) properties), the row limit (`BulkAuditRowLimit`) and the `BulkExecuted` event. On a class at audit level `Changes` or higher a bulk call writes **one audit entry per row it changed**, in the same transaction as the statement (see [Audit of bulk calls](#audit-of-bulk-calls)); at level `Basic` the stamps (`ModifiedAt`/`ModifiedBy`, `DeletedAt`/`DeletedBy`) are the audit.

## Usage

```csharp
int changed = await space.Query<Invoice>()
    .Where(i => i.Status == InvoiceStatus.Draft && i.Date < cutoff)
    .ExecuteUpdateAsync(s => s.Set(i => i.Status, InvoiceStatus.Expired), cancellationToken);

var logCutoff = cutoff.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
int removed = await space.Query<LogLine>()
    .Where(l => l.At < logCutoff)
    .ExecuteDeleteAsync(cancellationToken);
```

- Runs immediately — inside an open `ExecuteInTransaction` block behind a savepoint, or in its own transaction otherwise — never deferred to `CommitChanges`.
- **Tracked objects are not refreshed:** a versioned bulk update moves the row version, so a later version-checked write from a stale tracked object fails with `SpoConcurrencyException`. An update of only `[SpoNotVersioned]` fields does not move the version, and a class without versioning has no such guard. Reload the affected tracked rows to read the new values. Source: `NotVersionedTests.ABulkUpdateOfOnlySuchFieldsRaisesNoVersionAndAnyOtherFieldDoes`.
- **Numeric predicates:** the [comparison issue in `0.1.0-alpha.6`](querying.md#where-operators) also affected bulk conditions. Fixed on main, ships with `0.1.0-alpha.7`; affected older builds require constants of the column’s own type and no narrowing casts.
- **Query shapes:** `Where`, `IncludeDeleted`, `OnlyDeleted` and `IgnoreFilter`; any other operator (`OrderBy`, `Skip`, `Take`, `Select`, `Join`, `GroupBy`, `Include`) fails with `SPO1013`.
- **Set values (`SpoSetBuilder<T>`):** constants, captured values, fields of the same row, `+`, `-`, `*` on integers, `??`, and references (`Set(x => x.Customer, customer)` or `null`).
- **Soft delete:** `ExecuteDelete` on a soft-delete class marks `IsDeleted = true`, stamps `DeletedAt`/`DeletedBy` and increments `Version`. On a hard-delete class it deletes many-to-many link rows first and then the entity rows.

## Refusals (`SPO1177`)

Before any SQL runs, Frelis SPO refuses bulk calls that cannot safely honor a class's rules:

| Class or model rule | What is refused (`SPO1177`) | How to opt out |
|---|---|---|
| Entity has lifecycle hooks for the operation (`OnSaving` / `OnSavingServer` / `OnSaved` for update; `OnDeleting` / `OnDeleted` for delete) | `ExecuteUpdate` / `ExecuteDelete` | Call `.WithoutHooks()` on the query (hooks are skipped and no object events are raised) |
| Registered `ISpoWriteGate` does not implement `ISpoBulkWriteGate` | `ExecuteUpdate` / `ExecuteDelete` | Implement `ISpoBulkWriteGate` on the gate, or use a system ObjectSpace |
| Entity has aggregated (owned) children (`[SpoAggregated]`) | `ExecuteDelete` | None — load and delete through `CommitChanges` so children are deleted properly |
| Entity has a conditional sequential number (`[SpoSequential(AssignWhen = ...)]`) | `ExecuteUpdate` | None — conditional numbering runs in `CommitChanges` |
| Set target is denied by `ISpoFieldAccess` (write), or any read column in the filter / set expression / gate filter is denied (read) | `ExecuteUpdate` / `ExecuteDelete` | Throws `SpoAccessDeniedException` (`SPO1168`) or `SpoFieldNotGrantedException` (`SPO1169`) |
| Set reference (`Set(x => x.Ref, target)`) points to a row the context cannot read | `ExecuteUpdate` | Checked by a count query before the update; throws `SpoAccessDeniedException` (`SPO1168`) |
| The update restriction of a registered query filter (a row rule) names a set field | `ExecuteUpdate` from a non-system ObjectSpace | None — a commit checks the rule on the new values, a set statement cannot; change these rows through `CommitChanges`, or set only fields the rule does not name |
| Entity is at audit level `Changes` or higher and has classes below it in a hierarchy (or one of them is audited) | `ExecuteUpdate` / `ExecuteDelete` | None — throws `SPO1383`; the entry of a row would not know its class; change these rows through `CommitChanges` |
| `ExecuteDelete` (hard delete or purge) of an entity in a many-to-many association where either end is at audit level `Changes` or higher (also when the deleted class itself is at `Basic` and only the other end is audited) | `ExecuteDelete` | None — throws `SPO1383`; the link rows it removes would go unrecorded; change these rows through `CommitChanges` |

## Set-based write gate (`ISpoBulkWriteGate`)

A write gate that supports bulk operations implements `ISpoBulkWriteGate` in addition to `ISpoWriteGate`. `CheckBulk(SpoBulkChange change, ISpoExecutionContext context)` returns `SpoBulkGateResult.Allow`, `SpoBulkGateResult.Deny(reasonCode)` (throwing `SpoAccessDeniedException`, `SPO1168`), or `SpoBulkGateResult.AllowWith(SpoFilter)` to narrow the `WHERE` clause in SQL:

```csharp
public sealed class DraftOnlyBulkGate : ISpoWriteGate, ISpoBulkWriteGate
{
    public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context) => SpoGateResult.Allow;

    public SpoBulkGateResult CheckBulk(SpoBulkChange change, ISpoExecutionContext context) =>
        change.Type.ClrName == typeof(Invoice).FullName
            ? SpoBulkGateResult.AllowWith(SpoFilter.FromLambda<Invoice>(i => i.Status == InvoiceStatus.Draft))
            : SpoBulkGateResult.Allow;
}
```

## Audit of bulk calls

On a class at audit level `Changes` or higher the statement returns the keys of the rows it changed (`RETURNING`, `OUTPUT` on SQL Server) and one entry per row is written **in the same transaction** (or behind the savepoint of the open block), so the entries and the change stand or fall together; a failure after the statement undoes both.

- **Kind:** `BulkUpdate`, `BulkDelete` (a soft or hard delete) or `BulkPurge`: the bulk marker is the kind of the entry, stored and hashed with it, so no reason text can set or fake it. The entry carries the row's key and, where the statement raised it, the new row version, the company of the row and the owner of an aggregated child, as a commit's entry does. All entries of one call share one transaction id.
- **Reason:** the plain reason, when the ObjectSpace was given an `AuditReason` (the reason and the correlation id are used, not consumed: the next commit still carries them).
- **Level `Values`:** an update writes a value row per set field. A field set to a constant of plain text or a plain value records the **new value** and marks the old one `not recorded`: a bulk call loads no row and so records no old values. A field set from an expression (`x => x.Amount + 1`) differs per row, and a masked, hashed or excluded field is not written to the log; both are recorded as changed with treatment `Exclude`, without a value. A delete writes no value rows.
- **Old values:** because none are recorded, `GetStateAt` reports a field a bulk update changed as unknown (`"bulk"`) instead of reading an old value. That holds for the fields it set, for the columns the database fills (`[SpoDatabaseValue]`: a computed column or a trigger may follow a set field), and, at level `Changes`, where the entry has no value rows and so does not say which fields were set, for every field of the row. Fields a level `Values` entry does not name stay known. `Revert` of a bulk entry is refused (`SPO1389`). Readers that filter on `Update` or `Delete` see only the entries of commits; ask for the bulk kinds as well to see bulk changes.
- **Row limit:** more matching rows than `BulkAuditRowLimit` roll the call back with `SPO1178`, counting the rows that matched; nothing changes and no entry is written. Narrow the call or raise the limit on purpose.
- **Refused (`SPO1383`)** before any SQL: a class with classes below it in a hierarchy, and a hard delete or purge that removes the link rows of a many-to-many association with an audited end, whatever the level of the deleted class (a commit records those removals; a statement would not).
- **SQL Server:** `OUTPUT` without `INTO` is not allowed on a table with an enabled trigger; such a call fails and nothing changes.
- A raw SQL write (`ExecuteSql`) is **not** audited row by row: on an audited class it needs `AcceptUnaudited` and a reason and writes one `RawWrite` entry instead ([raw SQL](raw-sql.md), [audit](audit.md#audit-of-raw-sql-writes)).

## Row limit and `BulkExecuted` event

- **`SpoDataLayerOptions.BulkAuditRowLimit`** (default `10 000`): if a bulk statement affects more rows than the limit, Frelis SPO rolls back the statement (its transaction or savepoint) and throws `SPO1178`, naming the class, matched row count and limit.
- **`ISpoObjectSpace.BulkExecuted`:** raised once after each bulk call with `SpoBulkExecutedEventArgs` (`Type`, `Operation` = `Update`/`Delete`/`Purge`, `RowsAffected`). A handler that throws does not stop the others or the security-change sinks. Outside a block the failures reach the caller together as `SpoAfterCommitException` (`SPO1087`), and the change stands. Inside `ExecuteInTransaction` the call is only a savepoint: if the exception escapes the block, the block rolls back, the change does **not** stand and the sinks hear nothing; if the block catches it and commits, the change stands and the sinks are told with the commit. Do not treat a call whose exception left the block as committed.
- **Security-change sinks (`ISpoSecurityChangeSink`):** a bulk call on a `[SpoSecurityRelevant]` class that changed rows tells the sinks once the change stands. Inside `ExecuteInTransaction` the sinks hear of it when the outermost block commits (once per class for the block), and of nothing when the block or the savepoint of the call is rolled back. A raw SQL write on such a class is told the same way. If the outcome of the commit is unknown (`SpoCommitUncertainException`), or a callback behind the commit throws, the sinks are still told: the change may stand.

## Purging soft-deleted rows

To permanently remove soft-deleted rows (deleting many-to-many link rows first), combine `OnlyDeleted()` with `purge: true`:

```csharp
int purged = await space.Query<Invoice>()
    .OnlyDeleted()
    .Where(i => i.DeletedAt < retentionCutoff)
    .ExecuteDeleteAsync(purge: true, cancellationToken);
```

If any purged row is still referenced by a foreign key, the database refuses it as the typed foreign-key violation and the entire call rolls back.

Source: `BulkStatementTests`, `BulkGuardTests`, `BulkAuditTests` (run on SQLite, PostgreSQL and SQL Server).
