# ObjectSpace events

<!-- spo-feature: objectspace_events -->
Available since `0.1.0-alpha.2`. Current pre-release: `0.1.0-alpha.10`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

An ObjectSpace raises ordinary .NET events about its commit, about changes to its objects and about its own state. A form, a list, an audit module or a cache subscribes where it opens the ObjectSpace: events belong to one ObjectSpace, not to the model.

Hooks and events do different jobs. A [lifecycle hook](hooks.md) is the entity's own code and lives in the class. An event is for code outside the entity that watches many classes at once.

```csharp
using var space = model.OpenObjectSpace(connectionString);
space.ObjectSaving += (_, e) =>
{
    if (e.Object is Invoice { Total: < 0 })
        e.Reject("invoice.total.negative", "The total cannot be negative.", nameof(Invoice.Total));
};
space.Committed += (_, e) => log.LogInformation("{Inserted} inserted, {Updated} updated, {Deleted} deleted", e.Inserted.Count, e.Updated.Count, e.Deleted.Count);
```

Rules for all events:

- They are raised on the thread the call runs on. For an async call that is the thread that continues it; no synchronization context is captured, so a UI handler marshals to its own thread itself.
- An event without subscribers costs nothing: no arguments are created.
- Disposing the ObjectSpace clears every handler list.
- Handlers are sync code, also when the commit is async.

## The commit, phase by phase

| Phase | What runs | Event |
|---|---|---|
| 1 | The set of objects to write is fixed | `Committing`, also when nothing is pending |
| 2 | The saving passes: `OnSaving`, `OnDeleting`; no transaction yet | `ObjectSaving`, `ObjectDeleting`, right after the object's own hook |
| 3 | The transaction opens; `OnSavingServer` | none |
| 4 | The statements, then the database `COMMIT` | none |
| 5 | `OnSaved`, `OnDeleted` | `ObjectSaved`, `ObjectDeleted`, then `Committed` |
| any | A failure or a cancellation | `CommitFailed` or `CommitCancelled`, never both |

The events never change when a hook runs.

### `Committing`

Arguments: `Pending`, the objects the commit will write, and `Exclude(obj)`.

- A handler may create and delete objects through the ObjectSpace. They join the commit and get their own hooks, like objects a hook creates. See [audit rows](audit-rows.md) for an example.
- **Exclusion.** `e.Exclude(obj)` leaves an object out of this commit attempt: no hook, no event and no statement for it, also when another object's hook changes it later in the same commit. It stays tracked with its changes and is written by a later commit. Keeping the rest consistent (an excluded object another object refers to) is your job. If nothing remains, no transaction is opened and `Committed` is raised with empty lists.

### `ObjectSaving` and `ObjectDeleting`

Raised once per object in each pass in which its hook ran, for every class, whether it overrides the hook or not.

- `ObjectSaving`: `Object`, `IsNew`, and `Context` with what the hook gets: the changed properties, `Original<T>(propertyName)`, the execution context.
- `ObjectDeleting`: `Object`, `IsSoftDelete`, `IsPurge`, and `Context`.
- **Rejecting.** `Reject(code, message)` or `Reject(code, message, propertyName)` refuses the commit with a business reason. Every hook and handler of the pass still runs, then the commit throws `SpoCommitRejectedException` (`SPO1081`) with all rejections, and nothing is written. `code` is the stable key your application localizes by; `message` is a fallback text. `propertyName` lets a form mark the field; a name that is not a persistent property of the object is an `ArgumentException`.
- A handler may change objects like a hook; an object changed here gets its hook again in the next pass.

### `ObjectSaved`, `ObjectDeleted`, `Committed`

After the database committed. They observe: the data is stored and nothing a handler does can undo it.

- `ObjectSaved` and `ObjectDeleted` come after the object's own `OnSaved` or `OnDeleted`.
- `Committed` carries `Inserted`, `Updated` and `Deleted`: the objects this commit wrote. A restore counts as an update and a purge as a delete. `Result` is the full `SpoCommitResult` (restored and purged apart, and the link changes): the same instance `CommitChanges` returned ([Commit result](commit-result.md)). `Committed` is raised for a commit with nothing to save too, with `SpoCommitResult.Empty`.

### `CommitFailed` and `CommitCancelled`

- `CommitFailed`: the exception and the `Phase` it happened in (`Preparing`, `Saving`, `Server`, `Writing`). It is raised for every failure, the uncertain commit included ([Transactions and concurrency](transactions.md)).
- `CommitCancelled`: the phase in which the cancellation was seen. It is never raised after the database committed ([Cancellation](objectspace.md#cancellation)).
- After a cancellation or a failure with a confirmed rollback, no changes were saved and the pending edits remain. For an uncertain commit (`SPO1014`), the outcome is unknown: `CommitFailed` runs before the ObjectSpace is discarded. An exception in an after-commit handler is reported as `SpoAfterCommitException` (`SPO1087`) after the data is saved. Source: `CommitEventTests.AnUncertainCommitRaisesCommitFailedOnceBeforeTheObjectSpaceIsDiscarded`.

## Changes and state

| Event | Raised when | Arguments |
|---|---|---|
| `ObjectChanged` | You change a property of a tracked object through its setter. Not while loading and not for values Frelis SPO sets itself. After the object's own `OnChanged` and `PropertyChanged`. | The object, the property name, the old and the new value |
| `ObjectsChanged` | The set of objects in the ObjectSpace changed | A kind and the objects |
| `ObjectLoaded` | The ObjectSpace created an object from a row, after `OnLoaded`. Not for an object it already tracked, not for read-only objects. | The object |
| `ModifiedChanged` | `IsModified` flips | none; read `IsModified` |
| `RollingBack`, `RolledBack` | Around `Rollback()` | none |
| `ObjectReloaded` | `ReloadObject` applied the row | The object |
| `Refreshing`, `Refreshed` | Around `Refresh()` | `Refreshed`: the objects that left because their row was gone |

The kinds of `ObjectsChanged`:

| Kind | Meaning |
|---|---|
| `Created` | `CreateObject` made a new object |
| `DeleteMarked` | `Delete` marked a stored object |
| `Undeleted` | `Rollback` or `Refresh` cleared a delete mark |
| `Removed` | The object left the ObjectSpace: a new object was deleted or rolled back, a delete was committed, or a reload found its row missing |

A bound list can follow `ObjectsChanged` without a new query, and a Save button can follow `ModifiedChanged`.

`Rollback()` raises its events in this order: `RollingBack`, `PropertyChanged` for each restored property, `ObjectsChanged`, `ModifiedChanged`, `RolledBack`.

## What a handler may call

| Handler of | Reads | `CreateObject`, `Delete` | `CommitChanges`, `Rollback`, `ReloadObject`, `Refresh`, `Dispose` |
|---|---|---|---|
| `Committing`, `ObjectSaving`, `ObjectDeleting` | yes | yes, part of this commit | no |
| `ObjectSaved`, `ObjectDeleted`, `Committed` | yes | yes, written by the next commit | no |
| `CommitFailed`, `CommitCancelled` | yes | no | no |
| a change or state event raised inside a running call (`CreateObject`, `Delete`, `Rollback`, a reload, a commit) | yes | no | no |
| `ObjectChanged` and what follows it, raised by a setter you call outside any ObjectSpace call | yes | yes | yes |

A refused call throws `SPO1085`, which names the call.

## When a handler throws

- **Before the write** (`Committing`, `ObjectSaving`, `ObjectDeleting`): the commit fails with that exception and nothing is written. `CommitFailed` is raised.
- **After the commit** (`ObjectSaved`, `ObjectDeleted`, `Committed`): the data is stored, so every remaining hook and handler still runs. The commit then throws one `SpoAfterCommitException` (`SPO1087`) that holds all their exceptions. The commit itself succeeded.
- **`CommitFailed` and `CommitCancelled`:** an exception of a handler is not passed on; the caller gets the failure or the cancellation the event reports.
- **Change and state events:** the exception reaches the caller of the call that raised the event (the setter, `Rollback`, `ReloadObject`). The change the event reports has already happened.

## Not covered

- Change notifications of collections. The events of a nested ObjectSpace, `NestedCommitting` and `NestedCommitted`, are described on [Nested ObjectSpace](nested.md#what-the-commit-does).
- A cancel flag on the events: a handler refuses a commit by rejecting or throwing.
- Replacing the commit or rewriting its statements. This is not offered.

Sources: `CommitEventTests`, `StateEventTests`, `CommitEventIntentTests`, on SQLite and PostgreSQL.
