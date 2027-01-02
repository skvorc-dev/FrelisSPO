# Error handling

<!-- spo-feature: objectspace_crud -->
Available since `0.1.0-alpha.1`. Current pre-release: `0.1.0-alpha.11`.

Look up the cause and how to resolve a code in the [error-code catalog](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/error-codes.md).

Frelis SPO translates database constraint violations into provider-neutral, typed exceptions so application code does not parse database-specific error codes or messages.

## Runtime message translations

**Experimental, since `0.1.0-alpha.7`.** Runtime messages use the current UI culture. English is the neutral fallback, and German, Croatian
and Spanish ship with the libraries. Register trusted application text at startup to add a culture or override individual messages.

```csharp
using System.Globalization;
using Frelis.SPO.Abstractions.Localization;

SpoLocalization.RegisterCulture(CultureInfo.GetCultureInfo("fr"), new Dictionary<string, string>
{
    ["CoreMessages.TextContainsNul"] = "La colonne '{1}' de la table '{0}' contient un caractère NUL.",
});
```

A request whose UI culture is `fr-CA` can use the registered `fr` message. For each key, Frelis SPO checks the application's
current and parent cultures before asking the built-in resource manager. A one-string `de` override leaves the other bundled German
messages available. Unsupported cultures fall back to neutral English. A registration copies its entries and replaces only the keys
it supplies for that culture. With ASP.NET Core, set the UI culture using the application's request localization middleware.

Keys have the case-sensitive form `ResourceGroup.ResourceName`. The contract lists the composite format items and literal error codes
for every key. An override may reorder items, but must keep every item, including repetitions, and every literal error code. Invalid
registrations publish no entries. The existing message arguments and structured exception codes stay the same.
Code-only descriptions registered for the error catalog have no runtime message lookup and are refused as translation keys.
[Runtime message key contract](https://github.com/skvorc-dev/FrelisSPO/blob/main/src/Frelis.SPO.Abstractions/Resources/RuntimeMessageKeys.txt)

Roslyn diagnostics and code fixes keep their compiler-host culture and resource lookup. The runtime catalog is used by Abstractions,
Core, the SQLite, PostgreSQL and SQL Server providers, Hosting, Security, and the middle-tier server and client.

## Typed constraint violations

When a database operation fails because of a database constraint, `CommitChanges` (and `CommitChangesAsync`) throws a specialized subclass of `SpoConstraintViolationException`.

All constraint exceptions derive from `SpoConstraintViolationException` in the namespace `Frelis.SPO.Abstractions.Exceptions`:

| Exception type | Error code | Cause |
|----------------|------------|-------|
| `SpoUniqueViolationException` | `SPO1028` | A duplicate value violates a unique constraint or unique index. If the error names a constraint, use it to identify the fields involved. Use an existing row or correct the conflicting values before saving again. |
| `SpoForeignKeyViolationException` | `SPO1029` | A referenced row does not exist, or a referencing row exists on delete. |
| `SpoNotNullViolationException` | `SPO1030` | A `null` value was written to a required column. |
| `SpoCheckViolationException` | `SPO1031` | A value violates a database `CHECK` constraint. |
| `SpoConstraintViolationException` | `SPO1027` | Base exception for constraint violations. |

The four concrete constraint exceptions have public constructors for provider adapters. Application code normally catches these exceptions.

## Exception properties

Each constraint violation exception carries structured information reported by the provider:

- `Table`: The name of the table where the violation occurred (`string?`), or `null` when unknown.
- `Constraint`: The name of the constraint or index that failed (`string?`), or `null` when unknown. A foreign key Frelis SPO created is named `fk_<table>_<columns>` (shortened at the identifier limit) on every provider. SQLite does not report which foreign key failed: there `Constraint` is that name only when the table has one foreign key. A database created before `0.1.0-alpha.3` keeps the names it has (on PostgreSQL `<table>_<column>_fkey`) until it is recreated.
- `Columns`: The column names involved (`IReadOnlyList<string>`, empty list when unknown, never null).
- `Entity`: The entity's CLR name being saved (`string?`), or `null` when unknown.
- `Code`: The stable runtime code (`SPO1027`–`SPO1031`).
- `InnerException`: The original driver exception (such as `Microsoft.Data.Sqlite.SqliteException` or `Npgsql.PostgresException`).

### Privacy and data leak prevention

By design, **no row values or SQL statements ever appear in exception messages or properties**. Database-specific detail fields that might contain row values (such as PostgreSQL's `PostgresException.Detail`) are never exposed or copied.

### The inner provider exception may contain values

`InnerException` is the database driver's own exception, and its text may quote data: SQL Server puts the refused value into the message of a
duplicate key or a truncation, a trigger can raise any text, and PostgreSQL has a `Detail` line when the connection asks for it. It is kept for
your own code on the server, and your application owns where it writes it. **Don't send it to untrusted clients**, and don't put the result of
`exception.ToString()` into an answer or into a log that may not hold data. The middle tier sends a client its error code and safe fields only, and
its own log lines, spans and audit entries never hold an exception's message.

## Catching constraint violations

Applications can catch specific violation types to map them to domain-level errors:

```csharp
try
{
    space.CreateObject<User>().Email = "user@example.com";
    space.CommitChanges();
}
catch (SpoUniqueViolationException ex) when (ex.Constraint == "ux_user_email")
{
    // Handle duplicate email specifically
    Console.WriteLine($"Duplicate user email in table {ex.Table}");
}
catch (SpoForeignKeyViolationException)
{
    // Handle missing referenced entity
    Console.WriteLine($"Referenced parent entity does not exist");
}
catch (SpoConstraintViolationException ex)
{
    // General constraint violation fallback
    Console.WriteLine($"Database constraint {ex.Constraint} violated (code {ex.Code})");
}
```

Source: `ConstraintViolationTests.DuplicateUniqueIndexThrowsSpoUniqueViolationException`.

### From an index name to a message

For a unique index of the model (declared with `[SpoIndex]`, made for a one-to-one reference, or the index of a sequential
number), `Constraint` is the index name and `Columns` are its columns on every provider. An application that gives its indexes
names with `[SpoIndex(…, Name = "…")]` can keep one table from index name to message:

```csharp
var messages = new Dictionary<string, string>
{
    ["ux_customer_email"] = "A customer with this e-mail address already exists.",
    ["ux_customer_code"] = "This customer code is in use.",
};

try
{
    space.CommitChanges();
}
catch (SpoUniqueViolationException ex) when (ex.Constraint is { } index && messages.TryGetValue(index, out var message))
{
    Console.Error.WriteLine(message);
}
```

The exception holds names only, never the value that was refused. Source: `DeclaredIndexTests`.

## Provider mapping

Constraint violations are detected and mapped behind the dialect seam (`ISqlDialect.MapConstraintViolation`):

- **SQLite**: Extended result codes are inspected:
  - `SQLITE_CONSTRAINT_UNIQUE` (2067) and `SQLITE_CONSTRAINT_PRIMARYKEY` (1555) &rarr; `SpoUniqueViolationException`
  - `SQLITE_CONSTRAINT_FOREIGNKEY` (787) &rarr; `SpoForeignKeyViolationException`
  - `SQLITE_CONSTRAINT_NOTNULL` (1299) &rarr; `SpoNotNullViolationException`
  - `SQLITE_CONSTRAINT_CHECK` (275) &rarr; `SpoCheckViolationException`
  Table, column, and constraint names are parsed from SQLite's fixed driver messages.
- **PostgreSQL**: Standard SQL states (`SqlState`) are inspected:
  - `23505` (`unique_violation`) &rarr; `SpoUniqueViolationException`
  - `23503` (`foreign_key_violation`) &rarr; `SpoForeignKeyViolationException`
  - `23502` (`not_null_violation`) &rarr; `SpoNotNullViolationException`
  - `23514` (`check_violation`) &rarr; `SpoCheckViolationException`
  Structured properties (`Table`, `Constraint`, `Columns`) are extracted from `PostgresException`.

Unrelated statement errors such as syntax errors or missing columns propagate as their original database exceptions. PostgreSQL statement timeout (`57014`) and read-only transaction rejection (`25006`) currently surface as Npgsql `PostgresException` during statement execution. A lost connection is `SpoTransientException` (`SPO1260`). When it is lost during the commit and the outcome is unknown, the error is `SpoCommitUncertainException` (`SPO1014`): check the stored rows before you try again. See [Resilience](resilience.md).

## Lock errors and retry

When a statement loses against another transaction, the database's own error is mapped to a typed one, on every call of an ObjectSpace that reaches the database. The provider's exception is the `InnerException`; the message has no SQL and no values.

| Error | Code | Meaning | PostgreSQL | SQL Server | SQLite |
|---|---|---|---|---|---|
| `SpoLockTimeoutException` | `SPO1113` | A lock another transaction holds was not released within the lock wait, or no wait was allowed | `55P03` | 1222 | `SQLITE_BUSY` |
| `SpoDeadlockException` | `SPO1114` | The database ended this transaction to break a deadlock | `40P01` | 1205 | n/a |
| `SpoSerializationException` | `SPO1115` | The transaction could not be fitted in with a concurrent one at its isolation level | `40001` | 3960, 3961 | n/a |
| `SpoLockConflictException` | `SPO1116` | A conflict with a lock of the same connection | n/a | n/a | `SQLITE_LOCKED` |

The first three derive from `SpoTransientLockException`: nothing was wrong with the data, and running the work again usually succeeds. Catch the base class to handle all three alike. `SpoLockConflictException` is not one of them: the lock is the caller's own, so waiting does not help.

When one of these errors aborts a save before `COMMIT`, the changes are rolled back. If a tracked save fails, you can retry after resolving the cause. Before a configured transaction block retries, it discards the unsaved changes as described below. An error during `COMMIT` is `SPO1014` when the outcome is unknown. A mapped deferred constraint violation has a definite outcome, as does a before-send failure recognized by an opted-in tracked commit.

### Letting a block run again

A transaction block can ask to be run again after a `SpoTransientLockException`:

```csharp
await space.ExecuteInTransactionAsync(async scope =>
{
    var item = await space.GetForUpdateAsync<StockItem>(id, SpoLockMode.Exclusive);
    item!.Quantity -= 5;
    await space.CommitChangesAsync();
}, new SpoTransactionOptions { Retries = 2 });
```

`StockItem` is a made-up class. Before a new run the transaction is rolled back, the unsaved changes of the ObjectSpace are discarded (as by `Rollback()`), and a short pause follows: about 50, 150, then 400 milliseconds, a little different each time. `scope.Attempt` tells the block which run it is. After the last run the last error is thrown.

- **When a retry is safe.** The block runs once per attempt, so everything it does outside the database (a message it sends, a counter it keeps) happens once per attempt too. Keep such effects out of the block, or make them safe to repeat.
- **Why an ObjectSpace with unsaved changes refuses `Retries` (`SPO1117`).** A retry discards unsaved changes. Changes made before the block would be lost with it, so the block is refused before it starts. Commit or roll back first, or make the changes inside the block.
- **Objects loaded before the block** keep the values they were loaded with across runs. A block that depends on a row reads it inside the block; `GetForUpdate` refreshes an unchanged object.
- **This lock-retry path** does not retry cancellation, an uncertain commit (`SPO1014`), or a same-connection lock conflict (`SPO1116`). See [Resilience](resilience.md) for transient connection errors.
- **Where it is refused (`SPO1111`):** on a block inside a block, and on an ObjectSpace that runs in the application's own transaction.

Sources: `LockErrorTests`, `RowLockTests.WithRetriesTheBlockThatLostTheDeadlockRunsAgainAndBothCommit`, `SqliteWriteLockTests.ABlockWithRetriesRunsAgainWhenTheWriteLockIsHeldAndSucceedsOnceItIsFree`.

## Recovery and ObjectSpace state

When a constraint violation occurs during `CommitChanges` or `CommitChangesAsync`:

1. **Transaction is rolled back**: Any changes written to the database during the commit are completely rolled back.
2. **Tracking state is preserved**: In-memory entities remain in their tracked state with their current values, change bits and old values; only a successful commit clears them (see [Change tracking](tracking.md)). Audit times and "by" columns set for the commit are reverted.
3. **ObjectSpace is not discarded**: Unlike uncertain commits (`SpoCommitUncertainException`), the `ObjectSpace` remains healthy and open for further operations.
4. **A later commit can succeed**: Resolving the conflict or modifying entity properties allows a later `CommitChanges()` call to succeed without recreating the `ObjectSpace`. `Rollback()` gives the changes up instead.
5. **`CommitFailed` is raised** with the exception and the phase it happened in (see [Events](events.md)).

### Deferred constraint violations at commit

When constraints are deferred until commit time (for example, deferred foreign keys):

- A failure at commit time is recognized as a definite constraint failure, **not** an uncertain commit (`SpoCommitUncertainException`).
- A `SpoConstraintViolationException` (e.g. `SpoForeignKeyViolationException`) is thrown.
- The `ObjectSpace` remains valid and is not discarded.

Source: `ConstraintViolationTests.DeferredForeignKeyAtCommitThrowsSpoForeignKeyViolationException`.
