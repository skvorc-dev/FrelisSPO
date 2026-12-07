# Commit pipeline

**Status: specified** for the 10.0 target. Built on `main` today: the saving passes, the lifecycle hooks, collected
rejections and the after-commit exception (step F4, not yet declared in the feature manifest). Everything marked
"Planned" below is unavailable.

One save is one fixed sequence of phases. Every feature that takes part in a save has one place in it and no other.
Sources: D-78, D-121, D-123, D-124 (hooks), D-79 (events), D-86 (blocks), D-87 (numbers), D-88 (write gate), D-132
(result), step files P1-F4, P1-F5,
P1-F7, P1-F8, P1-F10,
P1-F11. The diagram is on the [overview](OVERVIEW.md).

The call is `CommitChanges` / `CommitChangesAsync` (D-80); the events the ObjectSpace raises on these phases are on the [ObjectSpace](objectspace.md#events) page.

## The phases in order

| # | Phase | What runs | Transaction | Status |
|---|---|---|---|---|
| 0 | Entry | Single-thread check (SPO1010), key rules for new objects | none | Available |
| 1 | Pending set | The set of objects to insert, update and delete is fixed. `Committing` is raised, also for an empty set, and may exclude objects | none | Event: Planned (step F5) |
| 2 | Saving passes | `OnSaving` for inserts and updates, `OnDeleting` for deletes; `ObjectSaving` / `ObjectDeleting` right after each object's hook. Key rules once more when a hook ran | none | Hooks: Available. Events: Planned (step F5) |
| 2b | Stage out | Root ObjectSpace only: file owners and types checked, content written to stores outside the database | none | Planned (step F5d) |
| 3a | Open | The transaction opens; inside a transaction block it is a savepoint instead | open | One transaction per save: Available. Savepoints in a block: Planned (step F7) |
| 3b | Locks | Rows that a server hook asked to lock (`[SpoHook(Lock = …)]`), in a fixed order | open | Planned (step F7) |
| 3c | Numbers | `[SpoSequential]` numbers are assigned, one statement per counter, counters in a fixed order | open | Available (step F8; user guide: `site/sequential-numbers.md`) |
| 3d | Server hook | `OnSavingServer`, once per inserted or updated object | open | Available |
| 3e | Gate | Permission set re-checked (step F14), the write gate with old and new values (step F10), the restriction rule for restricted persons (step F17) | open | Planned |
| 4a | Statements | Inserts, updates and deletes in the order of the reference graph; only changed columns are written; protected fields are encrypted (step F16); database file content is written with its row (step F5d); database-generated keys are read back (step F20); batches (step F6) | open | Statements: Available. The rest: Planned |
| 4b | Audit | One audit entry per saved object, after the entity statements | open | Planned (step F15) |
| 4c | Result | The commit result is built once; last cancellation point | open | Planned (step F11) |
| 4d | `COMMIT` | Not cancellable | closes | Available |
| 5a | Accept | Change bits and old values cleared; server-set values applied on a remote client before the hooks | none | Accept: Available. Server values: Planned (step F11) |
| 5b | After-commit hooks | `OnSaved`, `OnDeleted`, all of them, then `ObjectSaved`, `ObjectDeleted`, `Committed`; files of deleted rows removed from outside stores | none | Hooks: Available. Events: Planned (step F5) |
| 5c | Return | The commit result | none | Planned (step F11) |

A commit with nothing to save opens no transaction and, from step F11, returns one shared empty result without
allocating.

## Saving passes (phase 2) — Available

- **Pass 1** runs `OnSaving` for every object the commit inserts or updates. A later pass runs it for objects that
  joined the set and again for an object that *another* object's hook changed after its own hook ran (D-121). What an
  object changes on itself does not count. Passes repeat until one changes nothing, at most 10; then the commit fails
  with SPO1080 and nothing is written.
- **Why passes:** fail closed. A rule never passes on a value that another hook changed afterwards. Hooks must
  therefore be safe to run again.
- **Deletes** get `OnDeleting` only, soft or hard. A save rule never blocks a delete (D-123).
- **Rejections are collected.** `Reject(code, message)` does not stop the pass; every hook of the pass runs, then the
  commit throws one `SpoCommitRejectedException` (SPO1081) with all rejections. From step F5, `Reject` can also name
  the property (D-142).
- **What a hook may call** (D-123): from `OnSaving` and `OnDeleting`, reads on its own ObjectSpace, `CreateObject`
  and `Delete`; a created object joins the commit and gets its hook in the next pass. A refused call is SPO1085.
- **Sync and async:** a sync commit calls the sync form, an async commit awaits the async form. A class that overrides
  only the async form under a sync commit is SPO1082; the analyzer SPO0044 warns at build time.
- **A side per hook:** `[SpoHook(Client | Server | Both)]`. With a direct connection the client and server sides run
  in the same pass. The split matters for a remote ObjectSpace, which is after 10.0 (D-72).
- **A class without hooks costs nothing:** the generator emits a hook mask and the commit skips such classes.

## Inside the transaction (phase 3)

The order is fixed: locks, numbers, `OnSavingServer`, gate, statements (D-78, D-123, D-142).

- **Sequential numbers — Available (step F8, D-87; experimental).** An `int` or `long` property marked `[SpoSequential]` gets the next
  number of its series (`SeriesBy`, zero to four stored fields) when `AssignWhen` is true, or at insert without it.
  The counter lives in the system table `spo_sequence`, in the Frelis SPO-owned migration stream. A failed save rolls
  the counter back with the transaction, so there are no gaps. Once set, the number and its series fields are frozen.
  A unique index on series and number backs it in the database; soft-deleted rows stay in it. A series can be started
  from an older system's last number and only ever set upward. Formats, yearly resets and fiscal rules are the
  application's work. Numbers come before `OnSavingServer`, so a server hook can read the number.
- **`OnSavingServer` — Available.** It runs once per inserted or updated object after the passes
  settled. It may reject and may change its own object only. A change to another object, a created object or a delete
  in this phase fails the commit closed (SPO1086, rollback). It may read through its ObjectSpace, inside the
  transaction.
- **Write gate — Available, experimental (card P1.F10.8, D-88).** The gates registered with `UseWriteGate` see each
  change with its old and new values, inside the transaction behind `OnSavingServer`, and may deny it
  (`SpoAccessDeniedException`, SPO1168, rollback); built-in rules check readable reference targets, the query filter of
  updates and deletes on old and new values, and the company rules. See security-and-tenancy.md. With users and roles (step F14) the permission set is re-checked inside the transaction first, so a permission
  withdrawn during the edit is honoured. A denial names the rule, role and scope (D-105) and, at audit level Security,
  is recorded.

## Statements, audit and `COMMIT` (phase 4)

- **Statement order — Available.** Inserts, then updates and soft deletes, then real deletes, ordered by the reference
  graph. A cycle of required references is an activation error. Nothing cascades in the database: created schemas
  declare foreign keys without `ON DELETE` (D-63).
- **Optimistic concurrency — Available (D-31).** An update or delete checks the version column; a mismatch is
  `SpoConcurrencyException` and writes nothing.
- **Constraint violations — Available (D-62).** Unique, foreign-key, not-null and check violations are typed errors
  with names and never values.
- **Batches — Planned (steps F6b, F6; D-133).** Writes are batched by default. A batch that fails but would succeed
  row by row still fails the commit, and the error names the row.
- **Audit entries — Planned (step F15).** Written in the same transaction after the entity statements: a rollback
  leaves no audit row and a commit never succeeds without its audit rows.
- **Cancellation — Planned (step F5, D-81, D-142).** A token is observed at statement boundaries; the last point is
  before `COMMIT`, which is not cancellable. A cancelled commit rolls back and leaves the changes dirty.
- **Uncertain commit — Available (D-29).** When the outcome of `COMMIT` cannot be known, the error is
  `SpoCommitUncertainException` (SPO1014) with a summary of the unit's changes, and that ObjectSpace can no longer be
  used. It is never retried.

## After the commit (phase 5)

- **After-commit hooks — Available.** `OnSaved` and `OnDeleted` run once per object; one
  that throws does not stop the others. If any threw, the commit throws one `SpoAfterCommitException` (SPO1087), so a
  caller can always tell "the data is committed" from "nothing was written". The ObjectSpace stays usable. What these
  hooks change is a tracked change for the next commit. After-commit hooks are not durable delivery.
- **Commit result — Planned (step F11, D-132).** `CommitChanges` returns `SpoCommitResult`: the inserted, updated,
  deleted, restored and purged objects in save order, and the link changes. The `Committed` event, the
  uncertain-commit error and the after-commit exception carry the same instance. Inside a transaction block an inner
  commit's result is marked pending.
- **Server-set values — Planned (step F11).** Every field the server side of a save changed (server hooks, numbers,
  stamps, the version) is marked in a bit mask. With a direct connection those values are already on the objects. For
  a remote client they are filtered by what the user may read and applied before the after-commit hooks. Only values
  Frelis SPO sets flow back; database defaults and triggers are not read back here (see `[SpoDatabaseValue]` in
  [existing databases](existing-databases.md)).

## After a failure

| Failure | Written | State of the objects | Signal |
|---|---|---|---|
| Rejection, pass limit, a hook's exception, cancellation before phase 3 | nothing; no transaction was opened | Unchanged: new stays new, versions do not move, values the hooks set stay as tracked changes | SPO1081, SPO1080, the hook's exception, cancellation |
| Any failure inside the transaction | nothing (rollback) | The same: the user's values stay and stay dirty (D-30). Objects a hook created stay tracked as new, deletes it asked for stay pending (D-123) | The typed error; `CommitFailed` or `CommitCancelled`, never both (step F5) |
| `COMMIT` outcome unknown | unknown | The ObjectSpace is discarded | SPO1014 |
| An after-commit hook threw | everything | Committed state | SPO1087 |

The next commit runs the hooks again. That is why hooks must be safe to repeat.

## Variants of the pipeline

- **Inside `ExecuteInTransaction` — Planned (step F7).** Each inner commit is a savepoint that writes at once; stamps
  and versions are visible on the objects immediately; acceptance (phase 5) waits for the block's commit and runs
  once. See [transactions and locks](transactions.md).
- **On an application-owned transaction — Available (experimental, D-59).** The save is a savepoint in the
  application's transaction; the application commits. See [ObjectSpace](objectspace.md).
- **Nested ObjectSpace — tested, experimental (step F5b).** A child's commit runs phase 2 only (flagged as a nested commit), then
  merges into its parent. Phases 3 to 5 run at the root. A non-persistent ObjectSpace runs phase 2 with `IsInMemoryCommit` and accepts
  the changes in memory. See [ObjectSpace](objectspace.md).
- **Opt-in retry — Planned (step F23).** A whole commit outside a block may be re-run from phase 3 after a transient
  error when it is certain nothing was committed. The saving passes are not run again; after-commit hooks run once.
  See [diagnostics and resilience](diagnostics.md).
- **Bulk statements and raw writes — Planned (step F22).** They are not part of `CommitChanges` and do not use this
  pipeline. See [query](query.md).

## Not offered

Replacing the commit, rewriting its statements, per-class SQL overrides or custom CRUD (D-79, D-105 (6)). They would
bypass filters, tenant isolation, soft delete, versioning, audit and numbering.
