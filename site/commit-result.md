# The commit result and server changes

<!-- spo-feature: commit_result -->
Available since `0.1.0-alpha.3`. Current pre-release: `0.1.0-alpha.6`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

`CommitChanges()` and `CommitChangesAsync()` return a `SpoCommitResult`: what the commit saved. You may ignore it. Examples below are taken from the tests named under each one.

## What the result holds

| Member | What it lists |
|---|---|
| `Inserted` | The objects the commit inserted, in save order |
| `Updated` | The objects whose row was updated (a restored object is in `Restored`) |
| `Deleted` | Soft-deleted objects, and objects of a class without soft delete whose row was removed |
| `Restored`, `Purged` | Soft-deleted objects made live again; rows of a soft-delete class removed for good |
| `LinkChanges` | Links of many-to-many associations that were added or removed: the association name, both keys and `Added` |
| `IsNestedCommit` | True for the result of a nested ObjectSpace's commit (experimental): it lists the parent's instances and nothing was written ([Nested ObjectSpace](nested.md#what-the-commit-does)) |
| `Count`, `IsEmpty`, `IsPending` | The number of objects (links are not counted), whether the commit saved nothing at all, and whether the commit is pending (see below) |

Children that an owner's cascade deleted, restored or purged are listed too. A commit with nothing to save opens no transaction, runs no SQL and returns the one shared `SpoCommitResult.Empty`.

The result is built once, when the statements are done and before `COMMIT`. These are the same instance: the value `CommitChanges` returns, `SpoCommittedEventArgs.Result` of the `Committed` event, `SpoCommitUncertainException.Result` (`SPO1014`, so a caller that lost the answer knows what the commit tried to write) and `SpoAfterCommitException.Result` (`SPO1087`: the commit stands, so a caller that catches it still knows what was saved).

Tests: `CommitResultTests`.

## Inside a transaction block

An inner `CommitChanges` of an `ExecuteInTransaction` block returns a result whose `IsPending` is `true`: the block may still roll back, and then nothing in it was saved. The `Committed` event of the block carries the accepted, combined set once; its `IsPending` is `false` ([Transactions and concurrency](transactions.md)).

## Server changes

The server side of a commit sets values the client did not: sequential numbers, the version, stamps (`CreatedAt`, `ModifiedAt` and the "by" values), soft-delete fields and whatever `OnSavingServer` changed. With a direct connection those values are already on your objects. A remote ObjectSpace of a later plan needs them sent back, and the server side of this build can capture them:

```csharp
options.UseServerChangeSink(new MySink()); // on SpoDataLayerOptions
```

`ISpoServerChangeSink.ServerChanged(SpoServerChanges)` is called once per commit (or once per transaction block) that changed something, after the transaction committed and before `OnSaved`, `OnDeleted` and the `Committed` event. Without a sink nothing is captured and the commit costs the same as before.

- **What is in it.** One `SpoServerChangeEntry` per object: the operation, the entity ID, the key, the version and the fields the server side changed, by field number, with the typed CLR value the column stores (a `decimal` with its scale, a `DateTime` with its kind, an enum as its integer, a reference as its target's key). A write of a value equal to the current one is not a change. Values you set yourself are not in it.
- **What is left out, and why.** An entry for a row the committing context may not read (a registered read query filter, evaluated in memory) is dropped and counted nowhere, so the set does not tell that the row exists. A field the context may not read is left out; the version of a readable row stays. The hidden tenant and company columns are not fields.
- **Only values Frelis SPO sets.** Values the database fills on its own (defaults, computed columns, triggers) are not read back.
- **A transaction block** hands over one set at its end, with one entry per object; a rollback hands over nothing. A sink that throws does not undo the commit: its exception joins `SpoAfterCommitException`.

Tests: `ServerChangeCaptureTests`.

### Applying a set

A client ObjectSpace applies a set before the hooks behind the commit run, so `OnSaved` and the `Committed` handlers see the final values. The values are written without a change mark and without `OnChanging` or `OnChanged`; `PropertyChanged` is raised per property so a bound form updates; the original values follow, and the object counts as saved, so its next commit sends the right expected version. An inserted entry for an object the client does not hold is brought in as a saved object (without `AfterConstruction`); an unknown deleted, restored, purged or updated entry is ignored. A set naming an entity or a field number this model does not have fails with `SPO1182` before anything is applied.

The apply routine is internal: a remote ObjectSpace of a later plan calls it. Tests: `ServerChangeApplyTests`.

## Not covered

The wire format and the transport (later plan), results of failed commits (the errors carry their own details), a result for a whole block, file content and delayed slots.
