# Nested ObjectSpace

<!-- spo-feature: nested_objectspace -->
Available since `0.1.0-alpha.5`. Current pre-release: `0.1.0-alpha.10`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)). The tests run on SQLite, PostgreSQL and SQL Server, and through the middle tier.

A nested ObjectSpace is a **child unit of work**: it works on its own copies of the parent's objects, and its `CommitChanges()` merges what it changed **into the parent**. It writes nothing to the database. Only the root ObjectSpace writes, with its hooks, numbers, write gate and transaction. Use it for a dialog that has an OK and a Cancel button, a wizard step, or any edit you may throw away.

Each rule below names the test class that proves it.

## The dialog pattern

```csharp
// The parent is the form's ObjectSpace; invoice is one of its objects.
using var child = space.CreateNestedObjectSpace();
var inv = child.GetObject(invoice);          // the child's own copy, made on first touch
inv.Total = 42m;
var line = child.CreateObject<InvoiceLine>();
line.Invoice = inv;

// OK:
child.CommitChanges();                       // merges into `space`; nothing is written yet
await space.CommitChangesAsync();            // the root writes; hooks, numbers and the write gate run here

// Cancel: dispose the child (or call Rollback()); the parent and the database never saw anything.
```

- `child.Parent` is the parent and `child.IsNested` is true; a root has `Parent == null`. A child of a child is allowed, at any depth.
- Disposing a child discards its changes. Disposing a parent disposes its open children, which then throw `ObjectDisposedException`.
- After a commit the child stays usable: its objects are clean and it can be used again.

Sources: `NestedObjectSpaceTests`, `NestedCommitTests`, `NestedLifecycleTests`.

## Copies and `GetObject`

A child holds **its own copy** of every object it touches. The copy is made on first touch: `GetObject(obj)`, a query result, a reference that is followed, `GetObjectByKey` or a collection that is read.

- The copy takes the values of the **parent's instance**, with its uncommitted changes, not the values in the database.
- A copy has no change marks. `AfterConstruction` and the load hooks do not run for it, and `ObjectsChanged` reports nothing for the copy.
- A change to a copy is **not visible** on the parent's instance until the child commits.
- `child.GetObject(parentObject)` returns the child's copy; `parent.GetObject(copy)` returns the parent's instance. Both work across several levels.
- References of a copy point at the child's copies, made when you first read them. A child's object is never handed to the parent before a commit.
- A reference to an object the parent has marked for delete reads `null` in a child. The stored reference is unchanged until you set it, and a reference the parent had already read still reads the object there.
- A field the context may not read stays not granted in the copy and is never part of a merge. An erased protected value is copied as erased and is never merged back unless the child writes it.

Sources: `NestedObjectSpaceTests` (`AChangeInTheChildIsNotVisibleOnTheParentsInstanceAndGetObjectPairsTheInstancesBothWays`, `ACopyTakesTheParentsCurrentValuesWithNoChangeBitsAndRunsNoHook`), `NestedWiringTests` (`AReferenceToAnObjectTheParentMarkedReadsNullInAChildAndIsKeptUntilItIsSet`), `ProtectedFieldTests`.

## Queries in a child

A child query runs its SQL through the **root's connection** with the same translator the parent's query would use; the command log shows the same statement. The rows are then mapped through the identity maps of the chain, nearest first:

- A row the child already holds is the child's copy.
- A row only the parent (or a higher ancestor) holds becomes a fresh copy of that instance, with its uncommitted changes.
- A row that is marked for delete anywhere in the chain is **hidden**.
- An object that is **new** in the parent, or in the child, is **not a query result**. This is the same rule as inside one ObjectSpace: a query reads the database, and a pending new object is not in it. Take such an object with `GetObject` (a new object of the parent has a copy in the child) or `GetObjectByKey`.
- `Count`, `Any` and aggregates are the database's answer only, so they do not count pending objects either.
- Nothing is evaluated in memory: a predicate, a sort or a page is always SQL.

A **collection** of a copy is read from the parent's loaded collection when the parent has one, with no statement (its pending adds and removes count). Otherwise it is read through the root, with the ancestors' pending changes applied.

Sources: `NestedObjectSpaceTests` (`AQueryMapsItsRowsThroughTheChainNearestInstanceFirstAndHidesWhatTheParentDeleted`, `AChildQueryRunsTheStatementTheParentWouldRun`, `ACountAndAnAggregateInTheChildAreTheDatabasesAnswer`), `NestedWiringTests` (collections, streams and cursor pages, server-mode collections).

## What the commit does

`child.CommitChanges()` works in this order:

1. **The saving passes of the child.** `Committing`, `OnSaving`, `OnDeleting`, `ObjectSaving` and `ObjectDeleting` run, with `IsNestedCommit` true on the hook contexts ([Lifecycle hooks](hooks.md#hooks-in-a-nested-objectspace)). A rejection or a throwing handler fails the commit and merges nothing.
2. **`NestedCommitting`** is raised on the parent. A throwing handler merges nothing.
3. **Everything is checked, then merged.** The check is for conflicts (next section). The merge itself cannot fail: it copies **only the fields the child changed** into the parent's instances through their setters, creates the new objects (without `AfterConstruction`) and marks the deleted ones.
4. **`NestedCommitted`** is raised on the parent, with the parent's instances.

The child detaches every deleted object before notifying its own collections. When a merged reference moves an object between collections,
the parent's collection events run after the child has accepted the merge. A change made by a collection handler stays pending in the
ObjectSpace it edited and can be saved by that space's next commit.
If a handler changes a link or redirects a reference, subsequent collection notifications reflect the current relationship.

In company mode an object whose only change is the company `SetCompanyOf` gave it is changed too: it is in the `Updated` lists of
`NestedCommitting`, `NestedCommitted` and the result.

The commit returns a `SpoCommitResult` with `IsNestedCommit` true. It is the same instance as `NestedCommitted`'s `Result`, and its lists hold the **parent's** instances (restores in `Restored`, purges in `Purged`, many-to-many links in `LinkChanges`). A commit with nothing to merge returns an empty nested result. A setter hook or handler that throws during the merge does not stop it: the merge completes and the commit throws `SpoAfterCommitException` (`SPO1087`).

The server hooks, numbers, the write gate, transactions and the hooks behind a commit (`OnSavingServer`, `OnSaved`, `OnDeleted`, the `Committed` event) run **only at the root**, and the root runs the saving hooks again. A number is assigned at the root commit, and an object a child created gets its number then. A server change that is applied to a parent object counts as a write: a child that edited the same field conflicts on its next commit.

```csharp
space.NestedCommitting += (_, e) => Log($"{e.Inserted.Count} new, {e.Updated.Count} changed, {e.Deleted.Count} deleted (the child's objects)");
space.NestedCommitted += (_, e) => Refresh(e.Updated);   // the parent's instances; e.Result is the commit result
```

Sources: `NestedCompanyResultTests`, `NestedCommitTests`, `NestedWiringTests` (`AChildCommitReturnsTheResultTheEventCarriesAndItListsTheParentsInstances`, `ANumberComesWithTheRootCommitAndAChildCreatedObjectGetsItThen`).

## Conflicts

A child copies an object at one moment. If the parent, or another child's commit, changes the **same field** of the same object after that moment, the child's commit fails with `SpoNestedConflictException` (`SPO1315`). A different field of the same object is no conflict: both merge.

```csharp
try
{
    child.CommitChanges();
}
catch (SpoNestedConflictException ex)
{
    foreach (SpoNestedConflict conflict in ex.Conflicts)
        Show(conflict.Object, conflict.PropertyName, conflict.Kind);   // the child's object, the property, the kind
}
```

- **Nothing is merged**, and the child keeps its changes. `Conflicts` lists **every** problem, not only the first. The message names the entity, the property and the kind, never a value.
- The conflict does not go away by committing again. To continue, take the objects again in a new child and make the changes there.
- A child's own merge is no conflict for itself the next time.

| Kind (`SpoNestedConflictKind`) | Meaning |
|---|---|
| `Changed` | The same property was changed after the child copied it |
| `ChangedBeforeDelete` | The child deletes an object that was changed meanwhile |
| `Deleted` | The child changes or restores an object that was deleted or marked for delete meanwhile |
| `KeyInUse` | A new object of the child has an `Id` the parent already holds |
| `ReferenceKeyEmpty` | A reference points to an object whose application-assigned key is still empty |
| `ReferenceDeleted` | A reference (or an added many-to-many link) points to an object deleted above |
| `ReferenceUnknown` | A reference points to an object the parent does not know and the commit does not bring |

A parent `Rollback` or `ReloadObject` counts as a write of every field it puts back, so it conflicts with a child that changed those fields. A root commit stamps the system fields (the version and the audit stamps) and conflicts on those only. Deleting an object another child deleted too is no conflict. A new object conflicts with nothing unless its `Id` is held.

Sources: `NestedCommitTests` (`TheSecondChildToChangeTheSameFieldGetsTheConflictThatNamesObjectAndField`, `AConflictOnOneObjectMergesNothingOfTheOthersAndReportsEveryProblem`, `ADeleteConflictsWithAChangeMadeMeanwhile`), `NestedObjectSpaceTests` (the parent-write conflicts).

## Several children

A parent may have several open children at once. Each one copies and commits on its own, and each commit is checked against what the parent holds at that moment.

```csharp
using var a = space.CreateNestedObjectSpace();
using var b = space.CreateNestedObjectSpace();
a.GetObject(invoice).Total = 5m;
b.GetObject(invoice).Note = "from b";
a.CommitChanges();
b.CommitChanges();                           // different fields: both merged
```

If `b` had changed `Total` as well, `b.CommitChanges()` would throw `SpoNestedConflictException` for `Total`. A grandchild merges into its child, and that child into the root; a grandchild's field that the root changed meanwhile is a conflict too.

Sources: `NestedCommitTests` (`TwoChildrenThatChangeDifferentFieldsOfOneObjectBothMerge`, `AGrandchildMergesIntoTheChildAndTheChildIntoTheRoot`).

## Collections and many-to-many links

A line a child adds to an owner's collection, or removes from it, reaches the parent's loaded collection at the child commit and the database at the root commit. An aggregated item that is removed in a child is deleted at the root. A many-to-many add or remove in a child becomes a pending link of the parent and one link row at the root; the same pair from two children is one change. An added link to an object that is deleted above is a conflict of kind `ReferenceDeleted`, and nothing is merged.

Sources: `NestedWiringTests` (`ALineAddedAndALineRemovedInAChildReachTheParentsLoadedCollectionAndThenTheDatabase`, `AManyToManyLinkAddedAndOneRemovedInAChildBecomeOneLinkRowEachAtTheRoot`, `TheSameLinkFromTwoChildrenIsOneChangeAndOneRow`, `ALinkToATagTheParentDeletedIsAConflictAndNothingIsMerged`).

## Lifecycle, threads and cancellation

- The whole tree (parent and children) is used by **one thread at a time**. While a call runs on any ObjectSpace of the tree, a call on another one is refused (`SPO1010`). A hook or handler may do on another ObjectSpace of the tree what it may do on its own; a commit among those is refused (`SPO1085`).
- `Cancel()` on an ObjectSpace also cancels the calls in flight below it. A call a child makes inside its parent's call is cancelled with that call.
- `Rollback()` of a child discards its pending objects, field changes, delete and restore marks, and links. Loaded child collections reflect those changes being undone. `ReloadObject` and `Refresh` of a child copy again from the **nearest ancestor that holds the object**, with no statement. An object no ancestor holds is read from the database. An object that is deleted above leaves the child (`ReloadObject` gives `SPO1092`).
- A parent may roll back, refresh and commit while children are open. A child conflicts where it changed what the parent put back.
- If the root write fails before the transaction commits and the failure leaves the root usable, the merged changes remain pending in the root. A child that already merged stays clean. Another open child may still merge under the usual conflict rules. See [Resilience](resilience.md) for a commit of uncertain outcome.

Sources: `NestedLifecycleTests`.

## What a child cannot do

A child never writes to the database and never assigns numbers, so these are refused with `SPO1300`, before anything is sent: `ExecuteSql`, `ExecuteUpdate`, `ExecuteDelete`, `ExecuteInTransaction`, `GetForUpdate`, `AcceptSuppliedNumbers`, `SetNextNumber` and `CheckNumbers`. A child of a remote ObjectSpace reads through the same operation seam as its root and still lives on the client only; the remote refusal comes first there. Do such work on the root, before or after the dialog.

Other limits:

- **Files and images are not wired.** A child cannot stage a file and nothing moves to the parent at the merge; the wiring is planned.
- A conflict is found at the child commit, not while editing.
- Dialog controllers, OK and Cancel buttons and other UI helpers are not part of Frelis SPO.

Sources: `NestedWiringTests` (`BlocksLocksAndNumberAdministrationAreTypedErrorsInAChildAndInAPreview`), `NestedObjectSpaceTests`.

See also: [Non-persistent classes and ObjectSpace](non-persistent.md), [ObjectSpace](objectspace.md), [ObjectSpace events](events.md), [The commit result](commit-result.md), [Error codes](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/error-codes.md).
