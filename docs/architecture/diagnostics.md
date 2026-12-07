# Diagnostics and resilience

**Status: tested**: typed errors with stable codes, in four languages, that never carry SQL text or values; the trace
interface `ISpoTrace`; the ObjectSpace events; and, experimental and in no tagged build, logger events, spans, metrics,
the slow-statement warning and the opt-in retry. The user guides are [site/diagnostics.md](../../site/diagnostics.md)
and [site/resilience.md](../../site/resilience.md).

## Errors — Available

- Every error has a stable code that is the same in every language: `SPO0001`–`SPO0999` for build diagnostics,
  `SPO1001` and up for runtime exceptions. The list is [error codes](../error-codes.md). Codes are never reused.
- Messages come from resources in English, German, Croatian and Spanish.
- No message contains SQL text or values. Constraint violations carry table, constraint and column names from
  the provider's structured fields and never row data.
- A NULL in a NOT NULL column, a malformed stored value and similar are typed errors, never a driver cast error
.

## What an application can observe — Experimental

| Channel | Gives |
|---|---|
| Trace interface in `Core` | Every statement with operation, entity, SQL, parameter names and types, rows and time, with stable event numbers. Costs one check when off. No value, no key and no database error text in any event. The key and the changed fields are not in the events yet |
| `ILogger` events | Fixed, documented event ids, categories and levels. The bridge lives in the hosting package |
| `ActivitySource` spans | One span per ObjectSpace operation, named by the OpenTelemetry database conventions; statement spans only where the driver emits none |
| `Meter` | One meter: counters for caches, batches and retries, durations |
| `ToSqlString()` | The SQL of a query with parameter names and types |
| Repeated-statement warning | One warning per ObjectSpace when the same statement runs more than a threshold (default 10), naming the entity and association. A warning only, never a limit |
| Slow-statement warning | At one second by default |
| Analyzer warnings | A commit inside a loop; an unpaged query into a server-mode collection; `new` on an entity class outside an ObjectSpace (`SPO0047`); SQL text built as a `string` |

No OpenTelemetry package is referenced: spans and metrics use .NET's own diagnostics types.

## What never appears — a rule with tests

- **Values are off by default.** SQL text is shown without values. Parameter values appear only on an explicit
  switch, and never for protected, masked or secret fields. The switch (`LogParameterValues` on a data layer) is built: redaction is per statement and fails closed (a statement that names a table of a class
  with a protected, audit-masked or audit-excluded field or of a security-relevant class, or any table that is not a
  class's own, shows no string and no binary value; raw values need `SpoSql.Loggable`). Redaction per parameter is
  later work.
- SQL text built at run time is shown as a hash unless the application opts in.
- Connection strings, key material, passwords and codes never appear in any channel under any option.
- No event carries driver exception text (some drivers put values in messages).
- Each channel has a marker test that scans what it writes.

**Zero cost when nobody listens:** without a logger at the level, an activity listener or a meter listener, the commit
and query paths allocate and time the same as before. The default-on parts are held to the speed gate.

## Observing a commit

The ObjectSpace events (`Committing`, `Committed`, `CommitFailed`, `CommitCancelled`, the per-object events) are the
supported way to observe and extend a commit; see [ObjectSpace](objectspace.md#events). SQL logging and tracing are
observe-only. Replacing the commit or rewriting queries is not offered.

## Resilience — Experimental

- **Transient errors** are one typed error, mapped per provider.
- **Opt-in retry per data layer,** off by default (`RetryOnTransientError`), with exponential back-off and jitter. It
  honours cancellation, and the per-call timeout covers all attempts together.
- **Reads** are retried when the error came before any row was handed to the caller. A stream is not retried after
  its first row.
- **A whole commit outside a transaction block** is retried only when it is certain that nothing was committed. The
  retry re-runs the commit from the point where its transaction starts; the saving passes are not run again and the
  after-commit hooks run once. Between attempts the objects return to the failed-commit state (generated keys,
  numbers, stamps and versions restored).
- **Never retried:** a commit whose outcome is unknown (SPO1014); anything inside `ExecuteInTransaction` (blocks have
  their own opt-in retries); anything on an application-owned connection or transaction; bulk calls and raw
  writes; a cancelled call.
- Activation and the schema check use the same retry.

Lock timeouts, deadlocks and serialization failures are separate typed errors
([transactions and locks](transactions.md)).

## Schema drift — Available

The schema is checked once per model, database and mode at the first open, and a mismatch stops the open with a typed
error that names the missing or extra columns. Checking at every open is an opt-in (a schema change counter on SQLite,
one catalog fingerprint query on PostgreSQL, or an opt-in counter maintained by a database trigger).

## Not offered

Circuit breakers; retry for remote ObjectSpaces (later plan); a profiler UI; query tags before 10.1.
