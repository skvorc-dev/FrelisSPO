# Writing audit rows in the same commit

<!-- spo-feature: objectspace_events -->
Available since `0.1.0-alpha.2`. Current pre-release: `0.1.0-alpha.10`.

> **Use the built-in [audit trail](audit.md) first.** It records changes with levels, reads and a hash chain, and has been available since `0.1.0-alpha.5`. This page shows how an application writes rows of its own in the same commit, for example a business log with its own wording.

The `Committing` event of an ObjectSpace is raised when a commit starts, before any hook and before any SQL. Its handler sees every
object the commit will write and may create more objects in the same ObjectSpace. They are written by the same commit, so an audit
row commits or rolls back together with the change it describes.

**Experimental.** The events may still change before the developer preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)). The event behavior below is covered by `CommitEventIntentTests`, with conformance wrappers on SQLite, PostgreSQL and SQL Server. All events are described on the [Events](events.md) page.

```csharp
[SpoEntity("8c2f4a6e-1b3d-4e5f-9a7b-2c4e6f8a0b31")]
public partial class AuditRow : SPOBaseObject
{
    [SpoField(1)] public string Subject { get => field; set => SetPropertyValue(nameof(Subject), ref field, value); } = "";
    [SpoField(2)] public string Action { get => field; set => SetPropertyValue(nameof(Action), ref field, value); } = "";
    [SpoField(3)] public string Who { get => field; set => SetPropertyValue(nameof(Who), ref field, value); } = "";
}

public static class Audit
{
    // Call it where the application opens an ObjectSpace: events belong to one ObjectSpace, not to the model.
    public static void Attach(ISpoObjectSpace space)
    {
        var staged = new Dictionary<SPOLiteObject, AuditRow>(ReferenceEqualityComparer.Instance);
        space.Committing += (sender, e) =>
        {
            var own = (ISpoObjectSpace)sender!;
            // A subject may have been discarded or saved since a previous attempt.
            foreach (var pair in staged.ToArray())
            {
                if (e.Pending.Contains(pair.Key))
                    continue;
                if (e.Pending.Contains(pair.Value))
                    own.Delete(pair.Value);
                staged.Remove(pair.Key);
            }
            foreach (var obj in e.Pending)
            {
                if (obj is AuditRow)
                    continue;
                // Reuse only the row for this exact pending object after a failed attempt.
                if (!staged.TryGetValue(obj, out var row) || !e.Pending.Contains(row))
                {
                    row = own.CreateObject<AuditRow>();
                    staged[obj] = row;
                }
                row.Subject = obj.GetType().Name;
                row.Action = own.IsNewObject(obj) ? "Insert" : own.IsObjectToDelete(obj) ? "Delete" : "Update";
                row.Who = own.Context.UserId ?? "system";
            }
        };
        space.Committed += (_, _) => staged.Clear();
        space.RolledBack += (_, _) => staged.Clear();
    }
}

using var space = model.OpenObjectSpace(connectionString: connectionString, context: SpoExecutionContext.Create(b => b.UserId = "alice"));
Audit.Attach(space);
```

What to know:

- `e.Pending` is fixed when the event is raised: the objects the commit will write. Objects the handler creates are not in it, and
  the handler is not raised again for them in the same commit.
- The state readers tell what will happen to each object: `IsNewObject`, `IsObjectToDelete`, otherwise it is an update.
  `GetOriginalValue(obj, propertyName)` gives the value a changed property had before. For the changed fields of one object with
  their old and new values, subscribe to `ObjectSaving` instead: it is raised once per object, after the object's own `OnSaving`.
- Objects created with `CreateObject` in the handler take the normal insert path and are written in the same transaction.
- An exception thrown by the handler fails the commit: nothing is written. The objects it created stay tracked and pending, like
  every other change after a failed commit, so a handler that runs again on the retry must not create them twice (the check in the
  example). `Rollback()` drops them with the other changes.
- A handler may read through the ObjectSpace and call `CreateObject` and `Delete`. `CommitChanges`, `Rollback`, `ReloadObject`,
  `Refresh` and `Dispose` from a handler are refused with `SPO1085`.
- An async commit raises the same event; a handler is ordinary sync code.
- Audit times are stamped after the handlers ran. A handler sees the `CreatedAt` and `ModifiedAt` the application set (a default
  where it set none). A time set through the entity's own code in a handler counts as supplied, so with
  [KeepSuppliedAuditTimes](querying.md#keeping-supplied-audit-times) it is the one written.
- A commit with nothing pending still raises `Committing`, with an empty `Pending`.
- [Bulk statements](bulk.md) (`ExecuteUpdate`, `ExecuteDelete`) and [raw SQL writes](raw-sql.md#raw-sql-writes-executesql--executesqlasync) (`ExecuteSql`) run outside `CommitChanges` and do not raise `Committing` or `ObjectSaving`. Bulk calls stamp `ModifiedAt`/`ModifiedBy` or `DeletedAt`/`DeletedBy`, enforce `BulkAuditRowLimit` (`SPO1178`), and raise `ISpoObjectSpace.BulkExecuted` with the affected row count.

This example records pending intent when `Committing` runs. It labels an object by its class name and uses its instance to distinguish pending log rows. Later hooks and handlers can change the final write set. This example has no audit levels, no who-changed-what reports, no entries for bulk and raw writes, and no retention. For those use the built-in [audit trail](audit.md). For gating audit and privacy reads through `ISpoAuditAccess` (`spo.audit.read`, `spo.audit.decrypt`), see [Security](security.md).
