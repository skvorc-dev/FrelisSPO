# Transactions and concurrency

<!-- spo-feature: transactions, optimistic_concurrency, explicit_transactions, row_locks -->
Available since `0.1.0-alpha.1`. Current pre-release: `0.1.0-alpha.11`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).
> `ExecuteInTransaction` and `GetForUpdate` need `0.1.0-alpha.3` or later.

Each `CommitChanges` (and `CommitChangesAsync`) is one database transaction: all of its inserts, updates and deletes commit together, or none of them does. To run several commits and reads as one unit, put them in a block of `ExecuteInTransaction`. Inside a block, `GetForUpdate` reads a row and locks it. Examples below are copied from the tests named under each one.

## One commit is one transaction

Every change made since the last commit is written in one transaction. The changes can include an update, a delete and an insert.

```csharp
using (var space = model.OpenObjectSpace(connectionString))
{
    space.GetObjectByKey<Person>(keep)!.Name = "kept";
    space.Delete(space.GetObjectByKey<Person>(remove)!);
    space.CreateObject<Person>().Name = "new";
    space.CommitChanges();
}
```

Source: `TransactionTests.AllChangesOfOneSaveAreCommittedTogether`.

## A failed commit rolls back and keeps its changes pending

If a commit fails (here, a unique constraint), the rows it inserted earlier in the same commit are rolled back. The changes stay pending in the ObjectSpace, so the same commit can be retried once the cause is gone. Timestamps that the failed commit set are restored to their values from before the call. To give the changes up instead, call `Rollback()` (see [ObjectSpace](objectspace.md)).

```csharp
var first = space.CreateObject<Person>();
first.Name = "first";
space.CreateObject<Person>(clash).Name = "clash";     // clash: the Id of a row that already exists
var last = space.CreateObject<Person>();
last.Name = "last";
try
{
    space.CommitChanges();                            // throws; nothing is written, and "first" is rolled back
}
catch (Exception)
{
    // Handle the failure here, then retry or stop.
}

// The cause goes away: the same pending changes can be committed by retrying.
space.CommitChanges();
```

Source: `TransactionTests.ConstraintFailureInTheMiddleOfABatchRollsBackEarlierRowsAndKeepsEverythingPending`. The async commit behaves the same way: `TransactionTests.AsyncSaveRollsBackAndRetriesLikeTheSyncOne`. A failed update keeps the change and restores the timestamps too: `TransactionTests.FailedUpdateKeepsChangesPendingAndRestoresTimestamps`.

A cancellation before the database `COMMIT` starts rolls the commit back like a failure, and the changes stay pending (`TransactionTests.CancellationBeforeTheCommitRollsBackLikeAFailure`). Once the `COMMIT` has started, it runs to its end and cancellation is not observed (`TransactionTests.CancellationAfterTheCommitStartedIsNotObserved`). The whole cancellation contract is on the [ObjectSpace](objectspace.md#cancellation) page.

A transaction that cannot start (a refused or cancelled `BEGIN`, for example a SQLite write lock that is not free in time) leaves nothing
written and the changes pending. An ObjectSpace that opened its connection itself (one of a data layer) closes it and opens another at its
next call, so a connection in an unknown state is never reused; an ObjectSpace that was handed a connection keeps it.

## An uncertain commit: SPO1014 and SPO1015

If the database fails while the commit is in progress, Frelis SPO cannot tell whether the commit reached the database. It throws `SpoCommitUncertainException` (`SPO1014`) with a summary of the changes (`Changes`) and the underlying exception as `InnerException`. The ObjectSpace is then discarded: every call except `Dispose` throws `SpoObjectSpaceException` with code `SPO1015`.

```csharp
try
{
    space.CommitChanges();
}
catch (SpoCommitUncertainException ex)
{
    // Do not retry on this ObjectSpace. Read the rows in a new one to see what was stored.
    foreach (var change in ex.Changes)
        Console.WriteLine($"{change.Operation} {change.Entity} {change.Key}");
    space.Dispose();
}
```

Source: `TransactionTests.UncertainCommitThrowsWithAChangeSummaryAndDiscardsTheObjectSpace`. The summary holds the entity type, the key and the operation, never the values: the test checks that a value written in the failed commit does not appear in the message or the summary. If the commit reached the database before the failure, the rows are there, and the summary says what was attempted. `TransactionTests.UncertainCommitAfterTheDatabaseCommittedStillDiscardsTheObjectSpaceAsync` covers the async commit.

The test uses an internal fault injection seam to make the commit fail. Applications cannot use it, and they meet this case when the disk or the connection fails for real.

## Version conflicts: SPO1017

Every row of an `SPOObject<TKey>` or `SPOBaseObject` entity has a `Version`, unless versioning is switched off with `UseVersioning(false)` or `[SpoVersioning(false)]` (see [Querying](querying.md)). A `SPOLiteObject<TKey>` has no version. The version starts at 1 on insert and increments on every update and delete (except an update of only [fields that do not move it](#fields-that-do-not-move-the-row-version)). A commit whose row was changed or deleted by someone else since it was read fails with `SpoConcurrencyException` (`SPO1017`) and writes nothing. The exception names the entity and the key, and its `Object` is the tracked object whose check failed. The loser's pending changes are kept, and its in-memory version does not move on until a commit succeeds.

```csharp
using (var first = model.OpenObjectSpace(connectionString))
using (var second = model.OpenObjectSpace(connectionString))
{
    var loser = first.GetObjectByKey<Person>(id)!;   // read before the other writer commits
    second.GetObjectByKey<Person>(id)!.Name = "winner";
    second.CommitChanges();

    loser.Name = "loser";
    try
    {
        first.CommitChanges();
    }
    catch (SpoConcurrencyException)
    {
        // The commit wrote nothing. Reload the row and retry (see below).
    }
}
```

Source: `ConcurrencyTests.SecondWriterGetsSpoConcurrencyExceptionAndNothingOfItsSaveIsWritten`.

## Fields that do not move the row version

A view counter or a "last viewed" time makes every other writer's save conflict, although nobody edited anything. `[SpoNotVersioned]` marks such a property:

```csharp
[SpoEntity("9d5b1c27-6a0f-4f0e-9b2a-5b3e7c1d4a01")]
public partial class Page : SPOBaseObject
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2), SpoNotVersioned] public int Views { get => field; set => SetPropertyValue(nameof(Views), ref field, value); }
    [SpoField(3), SpoNotVersioned] public DateTime? LastViewedAt { get => field; set => SetPropertyValue(nameof(LastViewedAt), ref field, value); }
}
```

- A commit whose update of an object touches only such properties neither checks the row version nor raises it. It makes nobody's save fail, and nobody's earlier save makes it fail. The object keeps the version it was read with.
- An update that also changes any other property checks and raises the version as usual. So do a delete, a soft delete and a restore. Anything a hook changes in the same commit counts too.
- `ModifiedAt` and `ModifiedBy` are still stamped, and only the changed columns are written, so another writer's edits stay.
- The last writer wins on the marked property. Two writers who each add one to a counter they read lose one of the two. Where every increment counts, add in the database: `space.Query<Page>().Where(p => p.Id == id).ExecuteUpdate(s => s.Set(p => p.Views, p => p.Views + 1))`. A [bulk update](bulk.md) that sets only marked properties raises no version either.
- A row that was deleted meanwhile is still `SPO1017`. A row another writer soft-deleted takes the value: the version check that would have stopped it is the one switched off.
- Allowed on a `[SpoField]` property stored in one column. Not on `Id` or another system property (`SPO0188`), a reference, a sequential number, a complex value type or one of its members, or in a `[SpoNonPersistent]` class (`SPO0189`).
- A class with a legacy lock counter still refuses bulk updates (`SPO1177`).

Experimental. Source: `NotVersionedTests`, `NotVersionedDiagnosticTests`.

To recover in the same ObjectSpace, reload the object the exception names with `ReloadObject(ex.Object)`: it reads the row first and only then drops your changes (see [ObjectSpace](objectspace.md#reloadobject-and-refresh)). Or read the row again in a new ObjectSpace, apply the change to the reloaded entity, and commit. The reloaded entity has the new version:

```csharp
using var retry = model.OpenObjectSpace(connectionString);
var reloaded = retry.GetObjectByKey<Person>(id)!;   // Version is now 2
reloaded.Name = "retried";
retry.CommitChanges();                              // Version is now 3
```

Source: `ConcurrencyTests.RetryAfterReloadSucceedsWithTheNewVersion`. A `SPOLiteObject<TKey>` has no version check; see [Querying](querying.md).

A conflict with a soft delete made elsewhere keeps the row (`ConcurrencyTests.ConflictWithASoftDeleteFromAnotherObjectSpaceKeepsTheRow`). A row deleted elsewhere is a conflict, not a silent no-op (`ConcurrencyTests.RowDeletedElsewhereIsAConflictNotASilentNoOp`).

## Transaction blocks: several commits, all or nothing

A `CommitChanges` inside a block returns a result with `IsPending == true`: the block may still roll back, so nothing in it is accepted yet. The block's `Committed` event carries the combined result once, with `IsPending == false` ([Commit result](commit-result.md)).

`ExecuteInTransaction` (and `ExecuteInTransactionAsync`, each with and without a result) runs a block of work in one database transaction. The block's normal end commits. An exception rolls everything back and passes on unchanged. There is no commit or rollback call.

```csharp
space.ExecuteInTransaction(_ =>
{
    var first = space.CreateObject<Person>();
    first.Name = "first";
    space.CommitChanges();                  // written now; other connections do not see it yet

    var second = space.CreateObject<Person>();
    second.Name = "second";
    space.CommitChanges();
});                                         // both rows are committed here
```

Source: `TransactionBlockTests.TwoCommitsInABlockReachOtherConnectionsWhenTheBlockEnds`. A block that throws commits nothing: `TransactionBlockTests.ABlockThatThrowsCommitsNothingAndPassesTheExceptionOnUnchanged`.

Every call of the ObjectSpace inside the block runs in the block's transaction, so the block reads its own writes. A block does not commit pending changes by itself: only a `CommitChanges` inside it writes.

### What "written" means before the block commits

A `CommitChanges` inside a block writes at once and accepts nothing. The objects wait for the block's end.

| | Right after a commit inside the block | When the block has committed | When the block has rolled back |
|---|---|---|---|
| `Version`, `CreatedAt`, `ModifiedAt`, the "by" fields | the values the save set | stay | back to the values from before the block |
| The values you set | written | written | kept, and changed again |
| `IsModified`, `IsModifiedObject` | still true | false (unless changed since) | true |
| A new object: `IsNewObject` | still true; its `Id` can no longer change | false | true again |
| `GetOriginalValue`, `Original<T>` in a hook | the value from before the block | the written value | the value from before the block |
| A deleted object | still tracked and marked; `GetObjectByKey` returns null | gone from the ObjectSpace | still marked for delete |
| `OnSaved`, `OnDeleted`, `Committed` | not run | run once per object, and one `Committed` | not run; one `CommitFailed` or `CommitCancelled` |

After a block that rolled back, the same ObjectSpace can save everything with one plain `CommitChanges`: each row is written once.

Sources: `InnerCommitTests.AnInsertThenAChangeInOneBlockIsAnInsertAndAnUpdateOfTheChangedColumns`, `InnerCommitTests.TheOriginalValueStaysTheOneFromBeforeTheBlockUntilTheBlockCommits`, `InnerCommitTests.ABlockThatRollsBackPutsItsObjectsBackAndAPlainCommitThenWritesEachRowOnce`, `BlockOutcomeTests.TheHooksBehindACommitRunOnceWhenTheBlockHasCommitted`.

A commit that fails inside a block (a version conflict, a constraint, a rejection from a hook) throws the same typed error as outside one. Only its own statements are undone, its objects are as before it, and the block stays usable: catch the error and go on, or let it end the block. Source: `InnerCommitTests.AVersionConflictInsideABlockLeavesTheBlockUsableAndTheObjectAsItWas`.

`Rollback()` inside a block discards only what the block has not written yet.

### A block inside a block

A block inside a block is a savepoint. If it throws, its own writes are undone and its objects are what they were when it started; the exception passes on, and the outer block decides what happens next. If it ends normally, its writes stand or fall with the outer block.

```csharp
space.ExecuteInTransaction(_ =>
{
    SaveTheOrder(space);
    try
    {
        space.ExecuteInTransaction(_ => SaveTheOptionalPart(space));
    }
    catch (OptionalPartFailed)
    {
        // The optional part is undone; the order is still written and will be committed.
    }
});
```

The example is a sketch with made-up method names. The behaviour is tested in `TransactionBlockTests.ANestedBlockThatThrowsLosesItsWritesAndTheOuterBlockCommits`, `InnerCommitTests.ABlockInsideABlockThatFailsPutsBackOnlyWhatItWrote`.

### Rules of a block

- **One flow.** While a block runs, the ObjectSpace belongs to the code of the block: what it calls, what it awaits and the work it starts. A call from any other thread or task is `SPO1010`.
- **Cancellation.** The token passed to `ExecuteInTransactionAsync` and `Cancel()` cancel the calls inside the block and the block itself. A cancelled block rolls back and throws `OperationCanceledException`, also when its code swallowed the cancellation of a call.
- **Hooks.** A block cannot start from a hook or an event handler (`SPO1085`).
- **Options.** `SpoTransactionOptions` sets the lock wait, the isolation level and the retries of the outermost block. `Isolation` and `Retries` on a block inside a block are refused (`SPO1111`).
- **Unknown outcome.** If the block's `COMMIT` fails, the block throws `SPO1014` and the ObjectSpace is discarded, as for a plain commit (below).

Sources: `TransactionBlockRuleTests`, `BlockOutcomeTests`.

### Isolation level

Without `Isolation` a block runs at the database's default. `SpoIsolationLevel` asks for more:

| Level | PostgreSQL | SQL Server | SQLite |
|---|---|---|---|
| none given | the server's default, read committed unless configured otherwise | read committed (with row versions) | one writer at a time, which is serializable |
| `ReadCommitted` | read committed | read committed | serializable |
| `RepeatableRead` | repeatable read | snapshot isolation | serializable |
| `Serializable` | serializable | serializable | serializable |

`ISpoTransactionScope.Isolation` tells the block its level. Under `RepeatableRead` and `Serializable` the database may refuse a change with `SpoSerializationException`; see [Error handling](error-handling.md#lock-errors-and-retry).

Sources: `TransactionBlockRuleTests.ABlockRunsAtTheLevelItAsksFor`, `PostgreSqlIsolationTests`, `SqlServerIsolationTests`.

### On the application's own transaction

When the ObjectSpace was opened on a transaction the application owns (see [ObjectSpace](objectspace.md)), a block is a savepoint in that transaction. The block's end keeps or undoes its own writes; the application's commit or rollback decides about all of them. `Isolation` and `Retries` are refused there (`SPO1111`): Frelis SPO did not start that transaction.

If the application rolls its transaction back, Frelis SPO is not told: the objects still look saved. Dispose the ObjectSpace and open a new one.

For the same reason a commit there deletes no file content outside the database: [the orphan cleanup](files.md#maintenance) removes it once no row names it.

Source: `ApplicationConnectionTests.ABlockCommitsIntoTheApplicationsTransactionAndItsCommitMakesTheRowsVisible`.

## Row locks: GetForUpdate

`GetForUpdate` reads one object by its key and locks its row until the transaction ends. Use it when a block reads a value, decides, and writes: the lock keeps another transaction from changing the row in between.

```csharp
await space.ExecuteInTransactionAsync(async _ =>
{
    var item = await space.GetForUpdateAsync<StockItem>(id, SpoLockMode.Exclusive);
    item!.Quantity -= 5;
    await space.CommitChangesAsync();
});
```

`StockItem` is a made-up class. It is allowed inside a block and inside `OnSavingServer`; anywhere else it is refused (`SPO1112`), because the lock would be gone before the call returns. A missing or soft-deleted row is null.

For an object the ObjectSpace already tracks:

- without changes, it is refreshed from the locked row;
- with changes, it keeps them when the row still has the version the object was read with; otherwise the call throws `SpoConcurrencyException`. A change is never dropped silently;
- written by the running block, it is only locked.

### What each lock mode does, per provider

| | PostgreSQL | SQL Server | SQLite |
|---|---|---|---|
| `Shared` is | `FOR SHARE` | `WITH (REPEATABLEREAD, ROWLOCK)`: a shared lock held to the end | nothing: the block holds the database write lock |
| `Exclusive` is | `FOR NO KEY UPDATE` | `WITH (UPDLOCK, ROWLOCK)`: an update lock held to the end | nothing: the block holds the database write lock |
| `Shared` waits for | a change of the row, an `Exclusive` lock | a change of the row | n/a |
| `Shared` lets in | other `Shared` locks, plain reads | other `Shared` locks, `Exclusive` locks, plain reads | n/a |
| `Exclusive` waits for | a change of the row, a `Shared` lock, an `Exclusive` lock | a change of the row, an `Exclusive` lock | n/a |
| `Exclusive` lets in | plain reads | `Shared` locks, plain reads | n/a |
| A change of the row by others waits for | `Shared` and `Exclusive` | `Shared` and `Exclusive` | every write waits for the block |
| An insert of a row that refers to the locked row | not blocked | not blocked | waits for the block |
| No wait | `NOWAIT` | `NOWAIT` in the hint | no effect |

The one difference to remember: on SQL Server a request for `Exclusive` is granted while another transaction holds `Shared`; the change behind it then waits for the shared lock. On PostgreSQL the request itself waits. On both, two transactions that hold `Exclusive` cannot exist at once, and nobody changes a row that is locked in either mode.

On every provider an `Exclusive` lock leaves foreign-key checks alone: another transaction can insert a row that refers to the locked row, because the `Id` of a row never changes.

Sources: `GetForUpdateTests`, `RowLockTests` (PostgreSQL and SQL Server, with two real connections), golden SQL `row-locks.sql` of each provider.

### How long a lock is waited for

A wait is always bounded.

- The model's lock wait is 10 seconds; `SpoModelBuilder.UseLockWait` changes it.
- A block may set its own: `new SpoTransactionOptions { LockWait = TimeSpan.FromSeconds(3) }`. PostgreSQL and SQL Server apply it to every statement of the block; the session's own setting is back when the block ends.
- One `GetForUpdate` may set its own: `space.GetForUpdate<T>(id, SpoLockMode.Exclusive, TimeSpan.FromSeconds(1))`, or `SpoLockWait.NoWait` to fail at once.

A wait that runs out is `SpoLockTimeoutException` (`SPO1113`). The transaction stays usable: the block can catch the error and go on.

A plain `CommitChanges` outside a block sets no lock wait on PostgreSQL and SQL Server; it waits as the database session does.

### A lock in front of a server hook

`[SpoHook(SpoHookSide.Server, Lock = SpoLockMode.Exclusive)]` on `OnSavingServer` makes every commit lock the existing rows of the objects of that class it saves, before any server hook runs. The rows are locked in a fixed order (table name, then key), so two commits of the same objects never deadlock on each other. A row that is gone, or that has another version than the object was read with, fails the commit with the usual concurrency error before any hook has run. See [Hooks](hooks.md).

Source: `HookLockTests`.

## SQLite: one writer at a time

SQLite has no row locks. Every transaction Frelis SPO opens there, a plain `CommitChanges` too, takes the database write lock when it starts (`BEGIN IMMEDIATE`), so a save never fails half-way on a lock.

- The wait for the write lock is the lock wait in force (10 seconds by default). Its shortest value on SQLite is one second.
- If another connection holds the write lock longer, the call throws `SpoLockTimeoutException` (`SPO1113`). Nothing was written; the changes stay pending.
- Inside a block, `GetForUpdate` reads the row without a lock clause; the block's write lock already keeps every other writer out.
- Readers are not blocked on a file database (WAL journal).
- **Connection settings** are applied through SQLite's native API when a connection is opened, not with `PRAGMA` statements: foreign keys are switched on and checked on every open (a failure is an error, never silent), and the busy timeout is set. The `WAL` journal mode is stored in the database file, so it is set once per file per process, and always when the file did not exist at open; a file whose journal mode another tool changed stays changed until the next process start. In-memory databases keep their `memory` journal.

Source: `SqliteWriteLockTests`.

## Not covered

- Locking the rows of a query result or a list of keys; table locks; advisory locks.
- A plain `CommitChanges` or buffered read retries only when the data layer opts in to `RetryOnTransientError` and the [retry conditions](resilience.md) hold. An uncertain commit is never retried.
- Blocks on a nested or a remote ObjectSpace (later steps).
- Distributed transactions across databases.
- Reads that see changes pending in the ObjectSpace: queries read the database, as `Count` does (see [Querying](querying.md)).
