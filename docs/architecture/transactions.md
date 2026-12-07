# Transactions and locks

**Status: tested, experimental** (step F7). Available: one transaction per save, optimistic concurrency, typed constraint
errors, the uncertain-commit error, an ObjectSpace on the application's connection and transaction, transaction blocks,
row locks, typed lock errors and the opt-in retry of a block. The user guide is `site/transactions.md`; the exact API
and its limits are in [API stability](../api-stability.md).

Sources: D-29, D-31, D-59, D-61, D-62, D-86, D-142, step file P1-F7.

## One transaction per commit — Available

Each save runs in its own transaction (D-29, D-80): all changes of the unit are committed or none. A provider that
cannot do that fails closed at activation. The phases inside it are on the [commit pipeline](commit-pipeline.md) page.

- **Isolation** is each provider's default: SQLite serializable, PostgreSQL read committed (D-61), SQL Server read
  committed with row versions; it requires snapshot isolation at activation.
- **The guarantee against lost updates is the version check** (D-31), not the isolation level: an update or delete
  whose row version moved is `SpoConcurrencyException` and writes nothing.
- **An unknown `COMMIT` outcome** is `SpoCommitUncertainException` (SPO1014); the ObjectSpace is discarded (D-29).

## Transaction blocks — Available, experimental (D-86)

`ExecuteInTransaction` / `ExecuteInTransactionAsync` runs a block all-or-nothing.

- The block's normal end commits; an exception rolls back and passes on. There is no commit or rollback call on the
  scope.
- A `CommitChanges` inside the block writes at once, behind its own savepoint. Stamps and versions are visible on the
  objects immediately. Acceptance waits for the block's commit: the after-commit hooks and `Committed` run once.
- After the block rolls back, the system fields are back at their values from before the block, the user's changes are
  still there and still dirty, and one plain commit saves everything.
- Nested blocks are savepoints. Savepoint names are generated (`spo_<depth>_<n>`), never taken from input.
- On SQLite a write transaction takes the write lock up front, so a block cannot fail halfway on a lock upgrade.
- While a block runs the ObjectSpace belongs to the flow that runs it; one cancellation scope covers the block.
- A block may set its isolation level, its lock wait and its retries; a provider that cannot keep one of them refuses
  the block before a transaction opens (fail closed).

**How it is built.** The ObjectSpace keeps a written-in-block record per object, allocated at the first write inside a
block and held by the ObjectSpace, not by the entity, so an object that never joins a block pays nothing. A write
inside a block takes the change bits and old values off the object into the record: the object's own bits then mean
"changed since the block last wrote it", which is what the next commit of the block writes, and the commit code is the
same as outside a block. What the application is told (new, modified, original value) comes from the record. Records
are layered, one layer per running block: a nested block that fails undoes its layer, one that ends normally joins it
to the layer below, and the outermost commit accepts what is left.

Not yet: blocks on child and non-persistent ObjectSpaces (step F5b), numbers assigned inside a block (step F8), the
write gate (step F10), returned values per inner commit (step F11).

## Row locks — Available, experimental

`GetForUpdate` reads one row with a lock mode, inside a block or inside `OnSavingServer`:

| Mode | PostgreSQL | SQL Server | SQLite |
|---|---|---|---|
| `None` | plain read | plain read | plain read |
| `Shared` | `FOR SHARE` | `WITH (REPEATABLEREAD, ROWLOCK)` | the block already holds the database write lock |
| `Exclusive` | `FOR NO KEY UPDATE` (an `Id` never changes, so other writers' foreign-key checks are not blocked) | `WITH (UPDLOCK, ROWLOCK)` | the same |

The two servers differ in one point: PostgreSQL makes a request for `Exclusive` wait for a `Shared` lock; on SQL Server
the update lock is granted beside a shared lock and the change behind it waits. Neither has an exact match for the
other, and both keep foreign-key checks unblocked. The user guide has the full table.

The wait is bounded: 10 seconds by default, per block or per call, with a no-wait option. On PostgreSQL the locked read
runs behind a savepoint of its own, because a failed statement would otherwise abort the transaction. A server hook
can ask for a lock on the rows being saved with `[SpoHook(SpoHookSide.Server, Lock = …)]`; those locks are taken in a
fixed order (table, key) before the server hooks. Sequential numbers (step F8) are assigned behind the locks.

## Typed lock errors and retry — Available, experimental

Deadlocks, lock timeouts and serialization failures are typed errors (`SpoTransientLockException` and its three
kinds), mapped at every call of an ObjectSpace that reaches the database. A block can opt in to retries
(`SpoTransactionOptions.Retries`), which run the whole block again after such an error, on an ObjectSpace without
unsaved changes. A failed `COMMIT` with an unknown outcome is never retried. Retry after a transient connection error
outside a block is a separate, per-data-layer option (step F23; see [diagnostics and resilience](diagnostics.md)).

## Application-owned connection and transaction — Available, experimental (D-59)

An ObjectSpace can be opened on a connection, and optionally a transaction, that the application owns. Frelis SPO then
never opens, closes, commits or rolls back what it did not open; each save is a savepoint in the application's
transaction. The details and the limits are on the [ObjectSpace](objectspace.md) page. A block there is a savepoint in the
application's transaction; an isolation level and retries are refused, and the session's lock wait is the application's
again when the block ends.

## Not offered

Sharing one transaction between several ObjectSpaces that Frelis SPO opened; distributed transactions; a public
`Flush()` outside a block (D-29).
