# Bulk update and delete

<!-- spo-feature: bulk_update_delete -->
Since `0.1.0-alpha.3`

> **Alpha API.** This page shows `main`: `ExecuteUpdate` and `ExecuteDelete` are not in `0.1.0-alpha.2` or any earlier build. They are experimental (D-64, D-118 (4), D-137): their shape may still change before the first preview.

`ExecuteUpdate` and `ExecuteDelete` run a single set-based SQL statement immediately on the database. A bulk call **never** loads objects into memory, **never** refreshes tracked objects already in the ObjectSpace, **never** invokes lifecycle hooks (`OnSaving`, `OnDeleting`, `OnSavingServer`, `OnSaved`, `OnDeleted`) or `Committing`, and **never** records per-object old values. It **always** enforces tenant mode, company mode, soft delete, named global filters, registered query filters, field access, set-based write gates, version/modified/deleted stamps (no version for an update that sets only [`[SpoNotVersioned]`](transactions.md#fields-that-do-not-move-the-row-version) properties), the row limit (`BulkAuditRowLimit`) and the `BulkExecuted` event. *(Built-in per-row audit entries belong to planned step F15; today, bulk statements stamp `ModifiedAt`/`ModifiedBy` and `DeletedAt`/`DeletedBy`.)*

## Usage

```csharp
int changed = await space.Query<Invoice>()
    .Where(i => i.Status == InvoiceStatus.Draft && i.Date < cutoff)
    .ExecuteUpdateAsync(s => s.Set(i => i.Status, InvoiceStatus.Expired), cancellationToken);

int removed = await space.Query<LogLine>()
    .Where(l => l.At < cutoff)
    .ExecuteDeleteAsync(cancellationToken);
```

- Runs immediately — inside an open `ExecuteInTransaction` block behind a savepoint, or in its own transaction otherwise — never deferred to `CommitChanges`.
- **Tracked objects are not refreshed:** if the ObjectSpace already holds an object whose row was modified by `ExecuteUpdate`, its next `CommitChanges` fails with `SpoConcurrencyException` because the database `Version` was incremented.
- **Query shapes:** `Where`, `IncludeDeleted`, `OnlyDeleted` and `IgnoreFilter`; any other operator (`OrderBy`, `Skip`, `Take`, `Select`, `Join`, `GroupBy`, `Include`) fails with `SPO1013`.
- **Set values (`SpoSetBuilder<T>`):** constants, captured values, fields of the same row, `+`, `-`, `*` on integers, `??`, and references (`Set(x => x.Customer, customer)` or `null`).
- **Soft delete:** `ExecuteDelete` on a soft-delete class marks `IsDeleted = true`, stamps `DeletedAt`/`DeletedBy` and increments `Version`. On a hard-delete class it deletes many-to-many link rows first and then the entity rows.

## Refusals (`SPO1177`)

Before any SQL runs, FrankenSPO refuses bulk calls that cannot safely honor a class's rules:

| Class or model rule | What is refused (`SPO1177`) | How to opt out |
|---|---|---|
| Entity has lifecycle hooks for the operation (`OnSaving` / `OnSavingServer` / `OnSaved` for update; `OnDeleting` / `OnDeleted` for delete) | `ExecuteUpdate` / `ExecuteDelete` | Call `.WithoutHooks()` on the query (hooks are skipped and no object events are raised) |
| Registered `ISpoWriteGate` does not implement `ISpoBulkWriteGate` | `ExecuteUpdate` / `ExecuteDelete` | Implement `ISpoBulkWriteGate` on the gate, or use a system ObjectSpace |
| Entity has aggregated (owned) children (`[SpoAggregated]`) | `ExecuteDelete` | None — load and delete through `CommitChanges` so children are deleted properly |
| Entity has a conditional sequential number (`[SpoSequential(AssignWhen = ...)]`) | `ExecuteUpdate` | None — conditional numbering runs in `CommitChanges` |
| Set target is denied by `ISpoFieldAccess` (write), or any read column in the filter / set expression / gate filter is denied (read) | `ExecuteUpdate` / `ExecuteDelete` | Throws `SpoAccessDeniedException` (`SPO1168`) or `SpoFieldNotGrantedException` (`SPO1169`) |
| Set reference (`Set(x => x.Ref, target)`) points to a row the context cannot read | `ExecuteUpdate` | Checked by a count query before the update; throws `SpoAccessDeniedException` (`SPO1168`) |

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

## Row limit and `BulkExecuted` event

- **`SpoDataLayerOptions.BulkAuditRowLimit`** (default `10 000`): if a bulk statement affects more rows than the limit, FrankenSPO rolls back the statement (its transaction or savepoint) and throws `SPO1178`, naming the class, matched row count and limit.
- **`ISpoObjectSpace.BulkExecuted`:** raised once after each bulk call with `SpoBulkExecutedEventArgs` (`EntityType`, `Operation` = `Update`/`Delete`/`Purge`, `AffectedRows`).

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
