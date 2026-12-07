# ObjectSpace

**Status: tested** on SQLite and PostgreSQL for the API of step F5 (`objectspace_crud`, `objectspace_events`,
`sync_async_cancellation` and `readable_trace` in the feature manifest): identity map, tracking, create, read, update,
delete and soft delete with restore and purge, one atomic commit per call, rollback, reload and refresh, state readers,
read-only queries, events, cancellation per call, sync and async forms, a readable trace. The nested ObjectSpace and
non-persistent classes and ObjectSpace of step F5b are **tested on SQLite, experimental, not in a tagged build**
(`nested_objectspace` and `non_persistent_objects`; the PostgreSQL and SQL Server wrappers compile and were not run).
The user guides are [site/objectspace.md](../../site/objectspace.md), [site/events.md](../../site/events.md),
[site/nested.md](../../site/nested.md) and [site/non-persistent.md](../../site/non-persistent.md).

The ObjectSpace is the unit-of-work session: it loads, tracks and saves persistent objects. Sources: D-29, D-30, D-31,
D-35, D-79, D-80, D-81, D-82, D-112, D-118 (8), D-142, D-144, step files P1-F4,
P1-F5, P1-F5b,
P1-F9.

## Guarantees

1. **Identity map.** Within one ObjectSpace, loading the same entity type and key twice yields the same instance
   (D-35). Across a hierarchy the map is keyed by root type and `Id`.
2. **Tracking.** Objects loaded or created in an ObjectSpace are tracked by it ([tracking](tracking.md)). An object
   belongs to one ObjectSpace; `GetObject(obj)` gives the object of another ObjectSpace for the same row (D-106).
   An object made with `new` belongs to none and is never tracked (the analyzer warns, SPO0047).
3. **One unit of work.** Changes are collected in memory and written only by a commit, atomically
   ([commit pipeline](commit-pipeline.md)). Inside a transaction block a commit writes at once and is accepted when the
   block commits; a block that rolls back leaves the changes pending ([transactions](transactions.md)).
4. **Honest state after a failure.** After a failed or cancelled commit the user's values stay and stay dirty; nothing is
   reported as committed that was not (D-30).
5. **Uncertain commit.** When the outcome of `COMMIT` cannot be known, the error is `SpoCommitUncertainException`
   with a summary of the changes, and that ObjectSpace can no longer be used (D-29).
6. **One thread per ObjectSpace.** Misuse is detected and reported (SPO1010).
7. **No reflection** on the default path; metadata comes from the generator.
8. Queries issued through an ObjectSpace follow the [query and security contract](query-security.md).

## The API

| Member | Purpose | Status |
|---|---|---|
| `CreateObject<T>()`, `CreateObject<T>(key)`, `CreateObject(Type)` | Create a tracked object; runs `AfterConstruction` | Tested |
| `GetObjectByKey<T>(key)` / `Async` | Load by key through the identity map; a soft-deleted row is not found | Tested |
| `Query<T>()` | LINQ ([query](query.md)); `T` is checked against the model at the call (SPO1088) | Tested |
| `FindObject<T>(predicate)` / `Async` | The first match in key order, tracked, or null; the plan is cached per expression shape | Tested |
| `.ReadOnly()` on a query | Objects that are not tracked, belong to no ObjectSpace, and refuse every write (SPO1089) | Tested |
| `GetObject<T>(obj)` / `Async` | The object of **this** ObjectSpace for the same row as a read-only object or an object of another space | Tested |
| `Load` / `LoadAsync`, `Query(parent, collection)` | Explicit loads ([associations](associations.md)) | Tested |
| `Delete(obj)`, `Delete(objects)` | Soft or real delete at the next commit; a new object leaves the space at once | Tested |
| `Restore(obj)`, `Purge(obj)`, `.OnlyDeleted()` | Undo a soft delete; remove a soft-deleted row for good; query deleted rows only | Tested |
| `CommitChanges` / `Async` | The commit ([commit pipeline](commit-pipeline.md)) | Tested |
| `CommitChanges` returning `SpoCommitResult` | The commit and what it saved; the same instance goes to `Committed` and to the commit errors; the server-change sink and the internal apply routine ([user guide](../../site/commit-result.md)) | Tested |
| `Rollback()` | Discard the in-memory changes; new objects leave the space; no database call | Tested |
| `ReloadObject(obj)` / `Async` | Re-read one object: reads first, then replaces | Tested |
| `Refresh()` / `Async` | Discard all changes and re-read every tracked object | Tested |
| `ModifiedObjects`, `IsModified`, `IsModifiedObject`, `IsNewObject`, `IsObjectToDelete`, `GetOriginalValue` | State readers; `ModifiedObjects` is a snapshot per call | Tested |
| `Cancel()`, `CancellationToken` | Cancel the call in flight (or the next one); the token of the call in flight | Tested |
| Events | See [Events](#events) | Tested |
| `Context` | The [execution context](execution-context.md) | Tested, experimental |
| `ExecuteInTransaction`, `GetForUpdate` | [Transactions and locks](transactions.md) | Planned (step F7) |
| `SqlQuery<T>`, `ExecuteSql`, `ExecuteUpdate`, `ExecuteDelete` | Raw SQL and bulk statements ([query](query.md)) | Planned (steps F21, F22) |
| `CreateNestedObjectSpace()`, `Parent`, `IsNested`, `CreateNonPersistentObjectSpace()`, `IsNonPersistent` | See below | Tested, experimental (step F5b) |

Some members of the first alpha are gone: a one-time break on the alpha line (D-98). They are listed with their
replacements in the [release notes](../release-notes/0.1.0-alpha.2.md). Disposing an ObjectSpace discards its changes without an error
(D-142); with a trace it leaves one line that names how many and of which classes.

### Rules worth knowing

- **Rollback** restores the old values through the system path: no `OnChanging`/`OnChanged`, but `PropertyChanged` for
  each restored property, so a bound form updates. Delete, restore and purge marks are cleared.
- **ReloadObject reads first.** Only when the row is there are the object's changes dropped and the row applied
  (`OnLoading` and `OnLoaded` run again). A missing or no longer visible row is SPO1092 and the object leaves the
  space; a new object has no row (SPO1093). A failed or cancelled read leaves the object as it was.
- **Refresh** reads every row before it applies any, one keyed query per entity type in chunks, so a failed or
  cancelled refresh changes nothing. An object whose row is gone leaves the space without an error and is reported by
  `Refreshed`.
- **Restore and Purge** take effect at the commit. A restore is an update with the version check; a purge is one real
  `DELETE` with the version check and `OnDeleting` with `IsPurge`. An object that is neither soft-deleted nor (for
  `Purge`) marked for delete is SPO1094; a class without soft delete is SPO1013.
- **Read-only objects** may be kept after the ObjectSpace is disposed. Assigned to a reference property of a tracked
  object, only the key is copied and saved.
- **Queries read the database.** `FindObject`, `Count` and the others do not see objects that are only pending in
  memory; a predicate that only compares the `Id` looks in the identity map first.

## Object states

```mermaid
stateDiagram-v2
    [*] --> New: CreateObject
    [*] --> Unchanged: loaded
    New --> Unchanged: commit (insert)
    Unchanged --> Modified: a setter stores a different value
    Modified --> Unchanged: commit (update)
    Unchanged --> ToDelete: Delete
    Modified --> ToDelete: Delete
    ToDelete --> SoftDeleted: commit, soft delete on
    ToDelete --> [*]: commit, real delete
    SoftDeleted --> Unchanged: Restore and commit
    SoftDeleted --> [*]: Purge and commit
    New --> [*]: Rollback, or Delete
    Modified --> Unchanged: Rollback, ReloadObject or Refresh
    ToDelete --> Unchanged: Rollback or Refresh
```

A failed or cancelled commit moves nothing: every object keeps its state and its changed values (D-30, D-81, D-123).
A read-only object is outside this diagram: it is untracked and its setters throw (SPO1089).

## Sync, async and cancellation (D-81)

- Every call that touches the database has a sync and an async form. A sync call is real sync code, not sync over
  async: both forms run one shared core, and with `async: false` that core never awaits and never blocks on a task.
- **Cancellation is per call.** Each database call combines the token the caller passed, the ObjectSpace's
  request-aborted token and per-call timeout (`SpoObjectSpaceOptions`), and `Cancel()`. Nothing is created for it when
  none of them can cancel. `Cancel()` and the `CancellationToken` getter may be called from another thread and from a
  hook; with no call in flight `Cancel()` cancels the next call, once.
- **Where it is observed:** at statement boundaries. One long statement finishes on SQLite and on the sync path of
  PostgreSQL. In a commit the last point is just before `COMMIT`; `COMMIT` itself is not cancellable, and neither are
  the after-commit hooks. A failure of `COMMIT` is the uncertain-commit error SPO1014.
- **After a cancellation** the caller gets `OperationCanceledException`, a commit is rolled back, values, change bits
  and old values stay for a retry, and the ObjectSpace is usable again.
- **Browser rule.** Every sync member that touches the database carries `[UnsupportedOSPlatform("browser")]`, so the
  platform analyzer (CA1416) warns in a browser project; at run time such a call throws SPO1091, which names the async
  form.

## Events

Standard .NET events per ObjectSpace instance (D-79, D-142), raised on the thread the call runs on. An event without
subscribers allocates nothing; `Dispose` clears every handler list.

| Group | Events |
|---|---|
| Commit phases | `Committing` (may exclude objects, may create and delete), `ObjectSaving`, `ObjectDeleting` (may reject, also for one property), `ObjectSaved`, `ObjectDeleted`, `Committed` (inserted, updated and deleted objects), `CommitFailed` (exception and phase), `CommitCancelled` (phase) |
| Changes and state | `ObjectChanged` (property, old and new value), `ObjectsChanged` (with a kind: created, delete-marked, undeleted, removed), `ModifiedChanged` |
| Load and reload | `ObjectLoaded`, `ObjectReloaded`, `Refreshing`, `Refreshed` (the objects whose row was gone) |
| Rollback | `RollingBack`, `RolledBack` |
| Nested (step F5b, experimental) | `NestedCommitting`, `NestedCommitted` |

- Events hang on the fixed phases of the [commit pipeline](commit-pipeline.md) and never change when a hook runs:
  `Committing` in phase 1, `ObjectSaving` and `ObjectDeleting` right after the object's own hook in phase 2,
  `ObjectSaved`, `ObjectDeleted` and then `Committed` in phase 5. A failure or a cancellation raises `CommitFailed` or
  `CommitCancelled`, never both.
- **Handler exceptions follow the hook rules:** before the write a throwing handler fails the commit and nothing is
  written; after the commit every handler still runs and the failures join the one `SpoAfterCommitException`
  (SPO1087). A handler of a change or state event passes its exception to the caller of the call that raised it; the
  change it reports has already happened.
- **What a handler may call:** the handlers of `Committing`, `ObjectSaving` and `ObjectDeleting` as `OnSaving` (reads,
  `CreateObject`, `Delete`), those of `ObjectSaved`, `ObjectDeleted` and `Committed` as `OnSaved`; `CommitFailed`,
  `CommitCancelled` and the state events raised inside a call may read state only. `CommitChanges`, `Rollback`,
  `ReloadObject`, `Refresh` and `Dispose` from a handler are SPO1085.
- The events replace the before-save hook object of the first alpha. Replacing the commit or rewriting queries is not offered.

## Trace

`SpoModelBuilder.UseTrace(ISpoTrace)` sends every statement to a trace: operation, entity class, SQL text, parameter
names and types, rows and time; never a value (D-105), unless the data layer switched on `LogParameterValues` (redacted, D-190). Without a trace, or while it is not active, a statement costs
one check. An exception of the trace never changes the result of a database call. The logger adapter, spans and
metrics are planned ([diagnostics](diagnostics.md)).

## Where an ObjectSpace comes from

- **Today:** `SpoModelBuilder.Build(provider)` gives a `SpoModel`, and `SpoModel.OpenObjectSpace(…)` an
  ObjectSpace, optionally with `SpoObjectSpaceOptions` (per-call timeout, request-aborted token, execution context).
  These entry points stay.
- **Planned (step F9):** an ObjectSpace factory per data layer, from configuration or code, with one scoped
  ObjectSpace per dependency-injection scope that is never committed automatically, and a system ObjectSpace created
  with a reason. See [modules and packages](modules.md).

## Nested ObjectSpace — tested, experimental (step F5b, D-82, D-144)

`CreateNestedObjectSpace()` gives a child unit of work at any depth, for a dialog or a wizard.

- A child holds **its own copy** of every object it touches, made on first touch. Edits never show in the parent until
  the child commits. A parent may have several open children.
- A child commit validates first and then merges; the merge itself cannot fail. It copies only the fields the child
  changed. If the parent, or another child's commit, changed the same field of the same object after this child copied
  it, the commit fails with a typed conflict error that names the object and the field.
- `OnSaving` and `OnDeleting` run at the child commit (flagged as a nested commit, for early validation) and again at
  the root commit.
- Only the root writes to the database; numbers, the write gate and the transaction run there. Disposing a child
  discards its changes.
- A child's query runs its SQL through the root's connection with the same translator; nothing is evaluated in memory.
- A child shares its parent's cancellation token and refuses transaction blocks, row locks and number administration.
- A collection of a child's copy is read from its parent's loaded collection when there is one (no statement), else through the root;
  the child's many-to-many link changes move to the parent as pending links at the merge, and the commit returns a result with
  `IsNestedCommit` set that the `NestedCommitted` event carries too. Files and images (step F5d) are not wired yet: F5d
  has no code, so a child cannot stage a file today.
- Conflicts are found from per-object change versions that exist only once a space has had a child (an ObjectSpace
  without children pays nothing), and every system write (rollback, reload, root commit stamps, server changes) counts
  as a write. The conflict error is `SPO1315` with a list of `SpoNestedConflict`.
- A child refuses `ExecuteSql`, bulk statements, blocks, row locks and number administration with `SPO1300`.
  Guide: [Nested ObjectSpace](../../site/nested.md).

## Non-persistent objects and ObjectSpace — tested, experimental (step F5b, D-82, D-112)

- `[SpoNonPersistent]` classes behave like entities (an `Id`, tracking, hooks, notifications) and are never stored: no
  table, no migration, no statement, no number, and not in the commit result or the `Committed` lists. `Query<T>` on one
  is `SPO1318` unless the application registered a source for the class (`AddNonPersistentSource`, card P1.F5b.11): then
  lists, single results, counts and key lookups ask the source, in the process whose model registered it; the library
  evaluates no filter, sort or page. Generator errors `SPO0120` to `SPO0123`.
- `CreateNonPersistentObjectSpace(link)` (on the factory, with `link` null for none, or with an execution context for the tenant and
  companies of a model that has them; also on `ISpoObjectSpace` and `SpoModel`) gives an ObjectSpace that holds any
  objects, persistent classes included, and never writes to a database. With a linked ObjectSpace it loads real objects
  read-only through it, by the chain rule of a child, but it is not nested and merges nothing into the link. Hooks and
  notifications run (`IsInMemoryCommit` is true); `CommitChanges` accepts the changes in memory only. Without a link a
  read that needs a database is `SPO1319`; a read after the link is disposed is `SPO1320`; writes, locks, blocks and
  number administration are `SPO1321`. It is for wizards, simulations and previews. Guide:
  [Non-persistent classes and ObjectSpace](../../site/non-persistent.md).

## ObjectSpace on the application's connection and transaction (CONN-01) — tested, experimental

For a gradual switch from existing data access (experimental, D-64). A consumer's spike showed the need: a write through Frelis SPO's own connection
fails with "database is locked" while the application holds an open write transaction on the same SQLite file. Decisions:

- **Opt-in, typed to the provider.** Extension methods in the provider assemblies, because Core must not reference providers:
  `model.OpenObjectSpace(SqliteConnection, SqliteTransaction? = null, ISpoExecutionContext? = null, SpoSchemaMode? = null)` and the Npgsql
  equivalent. They use an internal seam of `SpoModel`; nothing in Core or Abstractions names a provider type.
- **Ownership.** Frelis SPO never opens, closes, commits, rolls back or disposes what it did not open. Disposing the ObjectSpace leaves the
  connection and the transaction as they were. With a transaction, reads and commits run inside it; **`CommitChanges` is a savepoint** in the
  application's transaction (`SAVEPOINT` / `RELEASE` on success, `ROLLBACK TO` on failure), so a failed commit leaves nothing behind and, on PostgreSQL,
  clears the aborted state a failed statement would leave in the application's transaction. The application commits. Without a transaction, each
  commit uses its own transaction on the application's connection, as for a connection Frelis SPO opened.
- **After the application rolls back,** the ObjectSpace's tracking is not told: saved objects still look saved but their rows are gone, and a later
  commit would update rows that do not exist. The rule is to dispose the ObjectSpace and open a new one after a rollback (tested and documented; no
  discard API, to keep the surface small).
- **Schema mode.** The model's mode is not applied to someone else's connection. The default check is `CheckOnly` (`RequireCurrent` if the model was built
  with it); the application may pass `CreateOrCheck` explicitly to create tables (inside its transaction); `Migrate` is refused (`ArgumentException`): upgrades
  run on a source Frelis SPO opens (`ApplyMigrations`). The check runs once per database and mode, as for a connection Frelis SPO opens
  (D-122); tables that `CreateOrCheck` creates inside the application's transaction are not remembered, because a rollback removes them.
- **Connection hook (SQLite).** The provider's `OnConnectionOpened` hook is applied once per connection object (tracked weakly), so the application passes
  a connection it opened itself and the hook still runs. `foreign_keys` is switched on if it is off outside a transaction; inside an open transaction it cannot be
  changed, so it fails with SPO1064. Journal mode and busy timeout are the application's.
- **Errors** (`SpoApplicationConnectionException`): SPO1062 connection not open, SPO1063 transaction of another connection or no longer active, SPO1064 settings.
- **Not covered:** a connection opened without the provider's pragmas other than `foreign_keys`; retry or reconnect; PostgreSQL needs no settings.

## Not offered

- Sharing one ObjectSpace between threads.
- Replacing the commit or rewriting its statements (D-79).
- HTTP endpoints for an ObjectSpace (WebAPI): planned after `10.0.0-preview.1`. The remote ObjectSpace itself is the experimental
  [middle tier](../../site/middle-tier.md).
- A discard API after the application rolled back its own transaction: dispose the ObjectSpace and open a new one.
