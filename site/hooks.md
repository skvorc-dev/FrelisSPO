# Lifecycle hooks

<!-- spo-feature: lifecycle_hooks -->
Available since `0.1.0-alpha.2`. Current pre-release: `0.1.0-alpha.11`.

**Experimental** ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)). An entity reacts to its own
life by overriding protected methods of its base class: when it is created, loaded, saved or deleted. This page says what calls
each hook, when, what the hook may do and what happens when it fails. Every rule names the test that proves it; the tests run on
SQLite and PostgreSQL. The design, phase by phase, is in the
[commit pipeline](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/architecture/commit-pipeline.md).

```csharp
[SpoEntity("70d602c0-3012-56d8-9456-e2696507d461")]
public partial class Invoice : SPOBaseObject
{
    [SpoField(1)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
    [SpoField(2)] public decimal Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }

    protected override void AfterConstruction() => Number = "draft";

    protected override void OnSaving(SpoSavingContext save)
    {
        if (Total < 0)
            save.Reject("INV-NEGATIVE", "An invoice total cannot be negative.");
    }
}
```

## The hooks

| Hook | Called by | When |
|---|---|---|
| `AfterConstruction()` | `CreateObject<T>()` | Once for a new object, after its `Id` is set and it is tracked |
| `OnLoading()`, `OnLoaded()` | every read that builds the object from a row | Before the row is read; after loading has ended |
| `OnChanging(name, old, new)`, `OnChanged(name, old, new)` | a property setter | Around a real change of a persistent property; see [change tracking](tracking.md) |
| `OnSaving(save)` | a commit | For every object it will insert or update, before the transaction, in passes |
| `OnDeleting(delete)` | a commit | For every saved object pending delete, before the transaction, in the same passes |
| `OnSavingServer(save)` | a commit | Once per inserted or updated object, inside the transaction, before the first statement. `[SpoHook(SpoHookSide.Server, Lock = SpoLockMode.Exclusive)]` makes the commit lock the object's row first (see [Transactions](transactions.md#a-lock-in-front-of-a-server-hook)) |
| `OnSaved()` | a commit | Once per inserted or updated object, after the commit succeeded |
| `OnDeleted()` | a commit | Once per deleted object, after the commit succeeded |

A class without an override pays nothing: the source generator records which hooks a class overrides, and a hook is called only
for a class that has it. Metadata without a hook mask gets no hook calls. A hook overridden only in a persistent parent class from another assembly is included in the derived class's hook mask (`HierarchyGenerationTests.AHookOverriddenOnlyInAParentOfAnotherAssemblyIsInTheDerivedMask`). Source:
`HookMaskGenerationTests`, `SavingHookTests.MetadataWithoutAHookMaskRunsNoSavingHook`,
`DeleteAndServerHookTests.MetadataWithoutAHookMaskRunsNoDeletingAndNoServerHook`, `SavedHookTests.MetadataWithoutAHookMaskRunsNeitherHook`.

## Creating and loading

- **`CreateObject<T>()`** returns a tracked new object with a filled `Guid` key; **`CreateObject<T>(key)`** takes the key you choose.
  `AfterConstruction` runs last, once; values it sets go through the normal setters and are saved. If it throws, the object is not
  tracked and the exception reaches the caller. A load does not call it.
- **`OnLoading`** runs before the row is read: `IsLoading` is true and the row overwrites what the hook sets. **`OnLoaded`** runs
  after loading has ended, so a persistent property assigned there is a tracked change that the next commit writes; keep derived
  display values in a property that is not persistent. For the rows of one statement every `OnLoading` runs first, then every
  `OnLoaded` in row order, once all rows are read: `OnLoaded` may therefore read through its ObjectSpace, and a read of
  a reference there is batched over the rows of the statement ([associations](associations.md#loading)). Both run for `GetObjectByKey`, `FindObject`, queries, `Include`, `Load` and `ReloadObject`, not for an object found in
  the identity map and not for a projection. A hook that throws fails the read and the object is not tracked.

Source: `CreateObjectAndLoadHookTests`.

## The commit, in order

`CommitChanges` and `CommitChangesAsync` run the hooks in a fixed order. The ObjectSpace raises its commit events on the same phases (see [Events](events.md)).

1. **Saving passes, before the transaction.** Pass 1 calls `OnSaving` for every object the commit will insert or update and
   `OnDeleting` for every saved object pending delete. A further pass covers the objects that joined (an object a hook created or
   changed) and calls `OnSaving` again for an object that *another* object's hook changed after its own hook ran, so a rule never
   passes on values that change afterwards. What an object changes on itself asks for no further run. `OnDeleting` runs once per
   commit. The order of the objects inside a pass is not guaranteed, and a hook must be safe to repeat. After 10 passes with a
   hook still due the commit fails (`SPO1080`). If an earlier hook changes fields on an object queued for soft deletion, that object
   runs `OnSaving` before `OnDeleting`.
2. **`OnSavingServer`, inside the transaction,** once per inserted or updated object, after the passes have settled and before
   the first statement. It may change its own object only; keep it short, because the transaction is open.
3. **The statements and the `COMMIT`.**
4. **`OnSaved` and `OnDeleted`, after the commit.** The objects are in their committed state: no longer new, without changes,
   with their new version; a deleted object has left the ObjectSpace.

A deleted object gets `OnDeleting` and `OnDeleted` only, so a save rule cannot block a plain delete. **A soft delete that also saves
changed values is checked like an update:** the object gets `OnSaving` first, then `OnDeleting`, and `OnSavingServer` in the transaction.
The values stay in the row and come back with `Restore`, so they have to be valid. A rejection reaches the user as for a save; after
`Rollback`, or after the value is corrected, the object can be deleted. What `OnDeleting` itself sets, such as a delete reason, asks for
no save rule, and a real delete writes no values, so it is not checked. `OnSaved` does not run for a deleted object.

A new object that is deleted before its first commit was never written and gets no hook. `OnDeleting` tells a soft delete from a real one through `delete.IsSoftDelete`.

Source: `SavingHookTests` (the passes), `DeleteAndServerHookTests.OnDeletingRunsOnceForASoftAndAHardDeleteBeforeTheTransaction`,
`AnUnchangedObjectAndARealDeleteGetOnDeletingOnly`, `ASoftDeleteThatSavesChangedValuesPassesTheSaveRulesFirst`, `OnSavingServerRunsOnceInsideTheTransactionBehindEveryOnSaving`,
`SavedHookTests.OnSavedRunsOnceAfterTheCommitForAnInsertAndAnUpdateOnTheCommittedObject`, `OnDeletedRunsOnceAfterTheCommitForASoftAndAHardDelete`.

### The saving context

`OnSaving` and `OnSavingServer` get a `SpoSavingContext`; `OnDeleting` gets a `SpoDeletingContext`. Do not keep a context beyond the
call.

| Member | Meaning |
|---|---|
| `IsNew` | The object was never written |
| `HasChanges`, `ChangedProperties` | Whether and which persistent properties changed since load or the last commit (no list is allocated) |
| `Original<T>(name)` | The value a property had before its first change |
| `IsSoftDelete` (deleting) | The delete only marks the row |
| `Reject(code, message)` | Rejects the commit with the application's own code and message |
| `Space`, `ExecutionContext`, `CancellationToken` | The ObjectSpace, its context (user, tenant) and the commit's token |
| `IsNestedCommit` | The commit of a nested ObjectSpace runs the hook (experimental) |
| `IsInMemoryCommit` | The commit runs in a non-persistent ObjectSpace: nothing is written, numbered or sent to a server (experimental) |

Source: `HookContextTests`, `SavingHookTests.OnSavingRunsForEveryInsertAndUpdateBeforeTheTransactionAndItsValuesAreSaved`.

### Rejecting a commit

`Reject` does not stop the pass: every hook of it runs, then the commit throws `SpoCommitRejectedException` (`SPO1081`) whose
`Rejections` list each object with its entity name, key, code and message, those of `OnDeleting` first. Nothing is written. A
rejection in `OnSavingServer` is reported after every server hook ran, and the transaction is rolled back.

```csharp
try
{
    space.CommitChanges();
}
catch (SpoCommitRejectedException ex)
{
    foreach (var rejection in ex.Rejections)
        Show(rejection.Entity, rejection.Code, rejection.Message);
}
```

Source: `SavingHookTests` (rejections of one pass), `DeleteAndServerHookTests.ASavingAndADeletingRejectionComeTogetherAndNothingIsWritten`,
`AServerRejectionRollsBackAfterEveryServerHookRanAndKeepsTheTrackingState`.

### Hooks in a nested ObjectSpace

The commit of a nested ObjectSpace (experimental) merges its changes into the parent and writes nothing. It runs `OnSaving` and
`OnDeleting` in the child, with `IsNestedCommit` true, so a rule can reject early; the root's commit runs them again. `OnSavingServer`,
`OnSaved` and `OnDeleted` run at the root only. A hook that **creates** an object therefore runs twice for one change: check whether the
object exists already, or leave it to the root.

```csharp
protected override void OnSaving(SpoSavingContext save)
{
    if (save.IsNew && !save.IsNestedCommit)
        save.Space.CreateObject<AuditNote>().Text = Number;
}
```

Source: `NestedCommitTests.AHookThatCreatesAnObjectAndSkipsANestedCommitCreatesItOnce`,
`TheHooksRunInTheChildAsANestedCommitAndAgainAtTheRoot`, `ARejectionInTheChildMergesNothing`.

### Hooks in a non-persistent ObjectSpace

The commit of a non-persistent ObjectSpace (experimental) runs `OnSaving`, `OnDeleting`, `OnSaved` and `OnDeleted` with `IsInMemoryCommit` true and writes nothing: no server hook, no number, no write gate. A hook that calls a service, writes a file or creates records of its own checks `IsInMemoryCommit` first. A child of a non-persistent ObjectSpace reports `IsNestedCommit`, not `IsInMemoryCommit`. See [Non-persistent classes and ObjectSpace](non-persistent.md).

```csharp
protected override void OnSaved()
{
    // Runs after an in-memory commit too: the object was accepted, not stored.
}

protected override void OnSaving(SpoSavingContext save)
{
    if (!save.IsInMemoryCommit)
        Notify(Number);   // a preview must not send anything
}
```

Source: `NonPersistentSpaceTests.CreateChangeDeleteAndCommitSendNoWriteAndLeaveTheLinkedObjectsAlone`, `ARejectionStopsTheInMemoryCommitAndCommittedListsTheLocalChanges`.

## What a hook may call on its ObjectSpace

| Running hook | Reads (`GetObjectByKey`, `FindObject`, queries, `Load`) | `CreateObject`, `Delete` | `CommitChanges`, `Rollback`, `ReloadObject`, `Refresh`, `Dispose` |
|---|---|---|---|
| `OnSaving`, `OnDeleting` | yes | yes | no |
| `OnSavingServer` | yes, inside the transaction | no | no |
| `OnSaved`, `OnDeleted` | yes | yes, saved by the next commit | no |
| `OnLoading` | no | no | no |
| `OnLoaded` | yes, also a lazy read of a reference or a collection | no | no |
| `AfterConstruction`, `OnChanging`, `OnChanged` | as the call around them | as the call around them | as the call around them |

- A call the table refuses throws `SpoObjectSpaceException` `SPO1085`, which names the call and the hook, and does nothing.
- To create rows during a commit, use `OnSaving` (it runs in the passes before the transaction), not `OnSavingServer`. With the
  middle tier, mark it `[SpoHook(SpoHookSide.Server)]` to create them on the server only; a refused call in a server hook reaches
  the client as `SPO1225`.
- An object that `OnSaving` or `OnDeleting` creates joins the commit and gets its own `OnSaving` in the next pass; an object it
  deletes gets its `OnDeleting`.
- `OnSavingServer` must not change another object: the saving hooks have finished and would not see the change, so the commit
  fails closed with `SPO1086` and rolls back.
- What `OnSaved` and `OnDeleted` change is a tracked change for the next commit; nothing is written for it now.
- One ObjectSpace is for one thread. While a hook runs, a call on its ObjectSpace is taken to come from that hook; a call from a
  property getter, a provider callback or another thread while rows are read or written is still `SPO1010`.

Source: `DeleteAndServerHookTests.OnSavingAndOnDeletingMayReadCreateAddAndDeleteThroughTheirObjectSpace`,
`LoadFromAHookFillsTheCollectionAndTracksWhatItLoads`, `ACallTheRunningHookMayNotMakeIsRefusedAndNothingIsWritten`,
`OnSavingServerMayReadAndTheReadRunsInsideTheTransaction`, `AServerHookThatChangesAnotherSavedObjectFailsClosed`,
`AServerHookThatCreatesAnObjectFailsClosedAndTheTrackingStateStays`,
`ACallFromBelowAHooksOwnCallIsStillConcurrentUse`, `SavedHookTests.TheHooksMayReadAndChangeAndTheChangeWaitsForTheNextCommit`,
`ACommitOrADisposeFromTheHooksIsRefusedAndTheCommitStands`, `CreateObjectAndLoadHookTests.TheObjectSpaceCannotBeCalledFromOnLoading`.

## Sync and async

Every commit hook has two forms: `OnSaving` and `OnSavingAsync`, and so on. A sync commit calls the sync form; an async commit
awaits the async form, whose default calls the sync one. So overriding only the sync form works for both.

A sync commit never blocks on async code. A class that overrides **only** the async form cannot be saved by `CommitChanges`: the
commit fails with `SPO1082` before any hook of that pass runs (for `OnSavingServer`, `OnSaved` and `OnDeleted` before the
transaction starts), and nothing is written. The build warns about such a class with `SPO0044`. Override the sync form too, or
commit with `CommitChangesAsync`. `AfterConstruction`, the load hooks and the setter hooks are sync only.

Source: `HookAnalyzerTests`, `SavingHookTests` (the `SPO1082` cases), `DeleteAndServerHookTests.AnAsyncOnlyOnDeletingIsRefusedByASyncCommitBeforeAnyHookRuns`,
`AnAsyncOnlyOnSavingServerIsRefusedBeforeTheTransactionStarts`, `SavedHookTests.AnAsyncOnlyOnSavedIsRefusedByASyncCommitBeforeAnythingIsWritten`.

## When a commit fails

| What happened | Written | Exception |
|---|---|---|
| A rejection, the pass limit, a hook's own exception or cancellation, before the transaction | nothing; no transaction was opened | `SPO1081`, `SPO1080`, the hook's exception, `OperationCanceledException` |
| A statement or `OnSavingServer` fails and the transaction rolls back | nothing | the exception of the failure |
| The database outcome of `COMMIT` is unknown | unknown; the ObjectSpace is discarded | `SpoCommitUncertainException` (`SPO1014`) |
| `OnSaved` or `OnDeleted` threw | **everything; the commit stands** | `SpoAfterCommitException` (`SPO1087`) |

- **A failed commit undoes nothing a hook did.** The values a hook set stay as tracked changes, the objects it created stay
  tracked as new and the deletes it asked for stay pending. The next commit runs the hooks again, so a hook that creates objects
  must be safe to repeat. Source: `DeleteAndServerHookTests.AFailedCommitUndoesNothingAHookDidAndTheRetryWritesEachRowOnce`.
- **After the commit every hook runs.** An `OnSaved` or `OnDeleted` that throws does not stop the others. Then one
  `SpoAfterCommitException` is thrown, also for a single failure; `InnerExceptions` holds each hook's exception in order. It is the
  only exception of a commit that means the changes are written: do not commit again because of it. No after-commit hook runs
  after a failed commit or one whose outcome is unknown (`SPO1014`). Source:
  `SavedHookTests.EveryHookRunsAndOneExceptionCarriesAllFailuresWhileTheCommitStands`, `NoHookRunsAfterACommitThatWroteNothing`,
  `NoHookRunsAfterACommitWhoseOutcomeIsUnknown`.
- Inside a transaction the application owns, the after-commit hooks run when the save joined that transaction; a later rollback
  by the application does not take them back. Source: `SavedHookTests.InsideTheApplicationsTransactionTheHooksRunWhenTheSaveJoinedIt`.

## The errors

| Code | Meaning | What to do |
|---|---|---|
| `SPO0044` (build warning) | A class overrides only the async form of a hook | Override the sync form too |
| `SPO1080` | The saving hooks did not settle after 10 passes | Make each hook set the same values when it runs again |
| `SPO1081` | Hooks rejected the commit | Show `Rejections`, let the user correct, commit again |
| `SPO1082` | A sync commit met an async-only hook | Override the sync form, or use `CommitChangesAsync` |
| `SPO1085` | A hook made a call on its ObjectSpace that it may not make | Move the work to a hook that may (see the table above) |
| `SPO1086` | `OnSavingServer` changed another object | Change other objects in `OnSaving` |
| `SPO1087` | The commit succeeded; an `OnSaved` or `OnDeleted` threw | Handle the failures; do not retry the commit |

All codes are in the [error code list](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/error-codes.md).

## Sides

A hook can declare where it runs with `[SpoHook(SpoHookSide.Client)]`, `Server` or `Both` (the default). With a direct connection,
the hook runs once whatever its side. A [middle-tier ObjectSpace](middle-tier.md#hooks-and-the-execution-context) runs client and server hooks on their specified sides, including both sides for an unmarked hook. Hooks of the server phase, such as `OnSavingServer`, run only on the server, inside its transaction, whatever their mark. A server hook's async form runs on the server even for a synchronous client commit.

For remote changes, the server applies the setters and runs its `OnSaving` passes before opening the write transaction. Inside that transaction,
`OnSavingServer` runs before the write gate. If the gate denies a field, the server rolls back the transaction and discards the pending changes from its hooks.

## Not there yet

- An option for the saving pass limit. The limit is ten passes (`SPO1080`).

See [ObjectSpace events](events.md) and [rollback and discard](objectspace.md#discarding-one-object) for reversing pending changes, including a delete, and [transactions](transactions.md#a-lock-in-front-of-a-server-hook) for row locks requested by server hooks.
