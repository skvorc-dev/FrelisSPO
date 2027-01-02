# Retries and transient errors

<!-- spo-feature: connection_resilience -->
Available since `0.1.0-alpha.5`. Current pre-release: `0.1.0-alpha.11`.

**Experimental.** The API may still change before the developer preview.

## Errors that may pass

- **`SpoTransientException` (`SPO1260`)**: the database or the network could not do the work now (a connection that could not be made or was
  lost, a server that is starting, a database file that cannot be opened). `Phase` says `BeforeSend` when nothing can have reached the
  database and `AfterSend` when something may have. A data layer reports a failed open as `SPO1132` with this error inside.
- **`SpoTransientLockException`**: a lock wait that ran out (`SpoLockTimeoutException`), a deadlock (`SpoDeadlockException`) or a
  serialization failure (`SpoSerializationException`). Nothing was wrong with the data.

## What Frelis SPO retries

A **transaction block that asks for it**: `SpoTransactionOptions.Retries` (0 by default) runs the block again when it ends with one of the
errors above before the commit. Before a new run the transaction is rolled back, the ObjectSpace's unsaved changes are discarded, and a short
pause follows (about 50, 150 and 400 milliseconds). The block must be safe to run again. Only the outermost block of a transaction Frelis SPO
opened may set it (`SPO1111`). A data layer can also opt in to retries outside a transaction block, as described below.

## What is never retried, and why

- **An uncertain commit** (`SPO1014`): the commit failed after the database may have received it. Read the affected rows to determine the
  outcome before sending the operation again.
- **Tracked commits and transaction blocks:** the ObjectSpace is discarded. Read the rows in a new ObjectSpace.
- **Standalone bulk and raw writes on a replaceable connection:** the next database call opens a fresh connection, and the space keeps its pending tracked changes.
- **Standalone bulk and raw writes on a caller-owned connection or one an open child or linked space is still using:** the ObjectSpace
  is discarded, and the caller retains ownership of any connection it supplied.
- **Remote bulk and raw writes:** the client refuses these calls with `SPO1216` before sending a request.
- **A cancellation**, and every other error: running it again would fail the same way or do what you asked to stop.
- **A plain `CommitChanges`, a query or a get**, unless the data layer switched on `RetryOnTransientError` (next section). After a failed
  commit the changes stay pending, so your code can commit again once the cause is gone. When a save, a read (also a streamed one or an audit call),
  a bulk or raw write or a transaction block ends with `SPO1260` on a connection Frelis SPO opened itself, the next call opens a fresh connection even when automatic
  retries are off. Inside a transaction block the connection stays until the outermost block has ended, so let that block end before you try again; the end of a nested block is not enough.
  A connection your code supplied stays yours to replace.
  Open nested and linked ObjectSpaces borrow the fresh connection on their next database operation and keep their tracked objects.

## Retry around whole reads and whole commits

Off by default. A data layer switches it on:

```csharp
options.RetryOnTransientError(maxRetries: 3, baseDelay: TimeSpan.FromMilliseconds(200));
```

- **Reads** (a query, `FindObject`, `GetObjectByKey`, `Load`) are tried again after a `SpoTransientException`. Every one of them reads all its rows before
  it returns anything, so the error always came before the caller saw a row. The failed connection is discarded and the retry opens a new one.
  A streamed read (`AsEnumerable`, `AsAsyncEnumerable`) is not retried at all: once it has handed a row to your code, running it again would repeat rows.
- **A commit** outside a transaction block is tried again only when it is certain that nothing was committed: the error came before `COMMIT` was
  sent, or the database answered `COMMIT` with a definite failure. The retry runs the commit again on a new connection with the same pending
  changes; the saving passes do not run again, server hooks run once per attempt, and the after-commit hooks run once, after the attempt that
  worked. Between attempts the objects are put back as a failed commit leaves them (a generated key is 0 again, an assigned number is free
  again, database-filled values and versions are restored), so a retry writes each row exactly once.
- **Only ObjectSpaces of a data layer retry** (they can open another connection); one made on a connection string or on your own connection never does.
  A server hook runs once per attempt, so a hook that creates new objects creates them again on each attempt.
- **The pause** between attempts doubles from `baseDelay`, with jitter, up to 5 seconds. It honors cancellation, and the per-call timeout
  (`SpoObjectSpaceOptions.Timeout`) covers all attempts together: a retry whose pause would not fit in the time left is not made.
- **Each retry** gives one warning event (`RetryAttempt`, 2403: the attempt, the pause and the error code, never the error's text), one count on
  `spo.retry.attempts` and one `spo.retry` event on the current span.
- **Never retried:** a commit whose outcome is unknown (`SPO1014`), anything inside `ExecuteInTransaction`, anything on a connection or
  transaction your application owns, a read made by a hook inside a running call, bulk calls, raw writes, a cancelled call, a remote ObjectSpace.
  After the last retry the last `SpoTransientException` surfaces.

## Watching availability

On PostgreSQL and SQL Server a data layer can be checked and watched while the application runs: [Availability](availability.md).

Source: `TransactionBlockTests`, `TransientErrorTests`, the provider dialect tests of the transient errors, `AvailabilityTests`.
