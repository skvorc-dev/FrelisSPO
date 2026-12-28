# ObjectSpace

<!-- spo-feature: objectspace_crud -->
Available since `0.1.0-alpha.1`. Current pre-release: `0.1.0-alpha.10`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

An ObjectSpace is one unit of work. It creates and loads objects, notices what you change, and writes all of it in one transaction when you commit. Each rule below names the test class that proves it on SQLite and PostgreSQL.

```csharp
var model = new SpoModelBuilder().AddModule<AppModule>().Build(provider);

using var space = model.OpenObjectSpace(connectionString);
var invoice = space.CreateObject<Invoice>();      // tracked from the start
invoice.Number = "2026-001";
space.CommitChanges();                            // one transaction

var same = space.GetObjectByKey<Invoice>(invoice.Id);   // the same instance: one object per row in an ObjectSpace
```

Rules that hold for every call:

- An object belongs to one ObjectSpace. An ObjectSpace is used by one thread at a time.
- Changes become visible to database queries when you commit them. Key lookups can also find objects already tracked in the current ObjectSpace.
- Disposing an ObjectSpace **discards** its uncommitted changes without an error and writes nothing.
- An object made with `new` belongs to no ObjectSpace and is never tracked or saved. The build warns about it (`SPO0047`); use `CreateObject`.

## Creating and reading

| Call | What it does |
|---|---|
| `CreateObject<T>()` | A new tracked object. A `Guid` key is filled (UUIDv7). `AfterConstruction` runs once. |
| `CreateObject<T>(key)` | The same with the key you choose (`Guid`, `string`, `int` or `long`). |
| `CreateObject(Type)` | The same for a type known only at run time. A type outside the model is `SPO1008`. |
| `GetObjectByKey<T>(key)` | The object with that key, or null. A tracked object is returned without a database call. A soft-deleted row is not found, unless this ObjectSpace already tracks the object. |
| `GetObjectsByKey<T>(keys)` | The objects with those keys, in the order of the keys; a key without one is left out, a key given twice has its object twice. Tracked objects are taken as they are; the rest are read with one statement, or one per chunk where the provider's parameter limit needs it. A view class works too (not through a middle-tier client). |
| `FindObject<T>(predicate)` | The first object that matches, in key order, or null. Tracked like a query result. |
| `Query<T>()` | A LINQ query ([Querying](querying.md)). A type that is not in the model fails at the call with `SPO1088`. |
| `Load`, `Query(parent, collection)` | Loads of associations up front, and a query of a collection. Reading an association that is not loaded loads it ([Associations](associations.md)). |

`GetObjectByKey`, `GetObjectsByKey`, `FindObject`, `Load` and the query terminals have async forms.

The `Guid` keys Frelis SPO fills are version-7 Guids that are ordered in the order they were made within one process, also within the same
millisecond (RFC 9562 §6.2). Across processes and machines they are ordered by their time only.

### Reading by runtime type

Use `Query(entityType)`, `GetObjectByKey(entityType, key)`, or `FindObject(entityType, filter)` when the registered type is only known at run time. The key lookup and filter search also have async forms. These overloads require dynamic code. `IsDisposed` reports whether an ObjectSpace or a locally owned factory has been disposed.

```csharp
var key = SpoKeyValue.FromKeyText(text, typeof(Guid));
var item = space.GetObjectByKey(entityType, key);
var invariantText = key.ToKeyText();
```

The text conversion supports single-column `Guid`, `string`, `int` and `long` values. It preserves strings exactly and uses invariant numeric and GUID formats. Malformed input, unsupported types and composite keys raise `SpoKeyTextException` (`SPO1505`). `ToString()` remains a diagnostic representation.

### Object handles

Experimental. `GetObjectHandle` formats a registered object's class and canonical key as versioned URL-safe text. In tenant mode the handle includes the tenant component of the stored identity, so repeated IDs in different tenants identify different rows.

```csharp
var handle = space.GetObjectHandle(invoice);
var loaded = await anotherSpace.GetObjectByHandleAsync(handle);
```

Resolving a handle applies the caller's tenant, company, permissions, read filters and soft-delete rules, including when the row is already tracked. A missing or filtered row returns null, including a new object whose key has not been committed. An invalid or foreign-class handle throws `SPO1633` with a message that omits its contents. The same formats work in local and middle-tier ObjectSpaces for the classes each supports.

### FindObject and pending changes

`FindObject` and `FindObjectAsync` normally match against stored column values. They return the first match by key, skipping objects pending deletion in this ObjectSpace. When a matching row is already tracked, you get that instance with its current in-memory values.

An equality predicate consisting only of `Id == value` checks the identity map first. This applies to both a lambda and a `SpoFilter`. A hit uses the tracked state without running a search statement, so it can return a new, unsaved object. A tracked object pending deletion or loaded as soft-deleted gives `null`. A key missing from the identity map is looked up in the database. Adding another condition to the key equality makes it a database search.

```csharp
var draft = space.CreateObject<Invoice>();
draft.Number = "DRAFT-001";
var key = draft.Id;

var byKey = space.FindObject<Invoice>(i => i.Id == key);        // draft
var byNumber = space.FindObject<Invoice>(i => i.Number == "DRAFT-001"); // null if no stored invoice matches
var fromQuery = space.Query<Invoice>().FirstOrDefault(i => i.Id == key); // null before the insert
```

See [Querying](querying.md#queries-and-pending-changes) for how this affects LINQ terminals. Unsupported predicates throw `SPO1013`.

Sources: `ObjectSpaceApiTests`, `FindObjectTests`, `CreateObjectAndLoadHookTests`.

A business method of an entity reaches its ObjectSpace through the protected `ObjectSpace` property (null for an object made with `new` and for a read-only object): `ObjectSpace!.CreateObject<ProductTax>()`. To create a child of a collection use `collection.AddNew()`, which creates and links it ([Associations](associations.md#creating-a-child-from-a-business-method)). Sources: `AddNewTests`.

## Read-only queries and `GetObject`

```csharp
var list = space.Query<Customer>().ReadOnly().OrderBy(c => c.Name).ToList();   // not tracked

var editable = space.GetObject(list[0]);    // this ObjectSpace's own, tracked object for the same row
editable.Name = "changed";
space.CommitChanges();
```

- A read-only object is not tracked and not in the identity map. Two read-only queries give two instances of the same row.
- It refuses every write: a setter throws `SpoObjectStateException` (`SPO1089`) before anything is stored. Its load hooks run as for any loaded object.
- Everything reached from it is read-only too, including what `Include` loaded. `Load`, `Delete`, `ReloadObject`, `Restore` and `Purge` refuse it as not tracked.
- It belongs to no ObjectSpace: you may keep it after the ObjectSpace is disposed and use it with several.
- It may be assigned to a reference property of a tracked object. Only its key is copied and saved; the read-only object is not attached and not changed.
- `GetObject(obj)` returns the object of **this** ObjectSpace for the same row: an object it already tracks as it is; for a read-only object or an object of another ObjectSpace the row is read by key. A row that no longer exists or is soft-deleted is `SPO1021`, but a soft-deleted object this ObjectSpace already tracks (a reference loaded it, for example) is returned. A new, never saved object of another ObjectSpace is `SPO1090`. `GetObjectAsync` follows the same rules.

Sources: `ReadOnlyQueryTests`, `SoftDeletedTargetTests`.

## Deleting, restoring, purging

| Call | What it does at the next commit |
|---|---|
| `Delete(obj)`, `Delete(objects)` | A soft delete (an `UPDATE`) where the class keeps soft delete, otherwise a real `DELETE`. A new object leaves the ObjectSpace at once and gets no hook. |
| `Restore(obj)` | Makes a soft-deleted object live again: an update with the version check. `OnSaving`, `OnSavingServer` and `OnSaved` run. |
| `Purge(obj)` | Removes a soft-deleted (or delete-marked) object for good: one real `DELETE` with the version check; `OnDeleting` sees `IsPurge`. A purge that finds no row is `SPO1021`. |

Deleted rows are hidden from queries. `IncludeDeleted()` adds them; `OnlyDeleted()` returns only them. On a class without soft delete both are `SPO1013`.

`Restore` or `Purge` of an object that is neither soft-deleted nor (for `Purge`) marked for delete is `SPO1094`: to purge a live object, delete it first.

Until the commit:

- A collection that is already loaded keeps listing an object you mark with `Delete`; a load made while it is marked leaves it out.
- [Owned objects](associations.md) are marked by the commit, not by `Delete`.
- A reference to a new object that you delete keeps pointing to it, and the commit then refuses it.

Sources: `DeleteTests`, `RestoreAndPurgeTests`, `CollectionPendingTests`, `AggregatedTests`.

## Committing

`CommitChanges()` and `CommitChangesAsync()` write every pending change in one transaction, or none of them ([Transactions and concurrency](transactions.md)). The hooks of the objects run in a fixed order ([Lifecycle hooks](hooks.md)) and the ObjectSpace raises its events on the same phases ([Events](events.md)).

`CommitChanges()` returns a `SpoCommitResult` that lists what the commit saved; you may ignore it ([Commit result and server changes](commit-result.md)). A commit with nothing to save opens no transaction.

After a cancelled commit or a failure with a confirmed rollback, the pending edits and their old values remain. Fix the cause and commit again, or give the changes up with `Rollback()`. An uncertain commit (`SPO1014`) discards the ObjectSpace because the database outcome is unknown. The security-change sinks receive the affected security-relevant types so they can invalidate cached permissions. A `SpoAfterCommitException` (`SPO1087`) reports a callback failure after a successful commit. Its commit result identifies the changes already saved. See [Transactions and concurrency](transactions.md).

## Rollback

`Rollback()` gives up everything that is not committed. It works in memory only and has no async form.

- Changed objects get their old values back. `OnChanging` and `OnChanged` do not run, but `PropertyChanged` is raised for each restored property, so a bound form updates.
- New objects leave the ObjectSpace. Using one with it afterwards is the "not tracked" error `SPO1012`.
- Objects marked for delete, restore or purge stay tracked and are no longer marked. A reference that was first read
  while its target was marked read `null`; after the rollback it gives the target again. The same holds after
  `Discard`, `Restore` and `ReloadObject` clear the mark. A reload repairs the reference before it announces the reloaded values.
  A nested ObjectSpace also repairs the reference when an ancestor
  clears the mark. A restore cascade repairs references to the owned objects it unmarks. Targets hidden by a filter or row
  rule still read as `null`.
- It is refused from a hook or an event handler of a running call (`SPO1085`).

Source: `RollbackAndStateTests`.

## Discarding one object

`Discard(obj)` takes back the pending change of one object and leaves every other object alone. It runs no SQL.

```csharp
space.Discard(line);           // one line of the dialog is given up
space.CommitChanges();         // the rest is saved
```

| Before | After |
|---|---|
| Changed | The values of load or of the last commit are back; only `PropertyChanged` is raised, as for `Rollback`. |
| Marked for delete, restore or purge | The mark is gone; a child removed from an aggregated collection is back in it. |
| New | Gone from the ObjectSpace, with the new objects its aggregated associations hold. |
| Linked or unlinked (many-to-many) | The pending links of the object are undone in both loaded collections. |

An object that refers to a discarded new object keeps its reference, and a commit then refuses it: discard or change that object too. Inside a transaction block only what the block has not written is discarded. In a [nested ObjectSpace](nested.md) the copy goes back to what it was copied or last merged as. It is refused from a commit, a hook or a handler (`SPO1085`). There is no way to mark an object changed without a setter.

Experimental. Source: `DiscardTests`.

## ReloadObject and Refresh

`ReloadObject(obj)` reads one object again. **It reads first:** only when the row is there are your changes to that object dropped and the row's values applied. `OnLoading` and `OnLoaded` run again.

- The row is gone, or soft-deleted and so not visible: `SPO1092`, and the object leaves the ObjectSpace.
- A new object that was never committed has no row: `SPO1093`.
- A failed or cancelled read leaves the object exactly as it was.
- Pending many-to-many links stay pending; `Discard` is what undoes them.
- Reloading an owner keeps the delete mark of an object you removed from its aggregated collection yourself.

`Refresh()` reads the whole ObjectSpace again. All pending changes are given up, as by `Rollback`, and every tracked object is read again, one query per class. An object whose row is gone leaves the ObjectSpace **without an error**, so one missing row does not stop the refresh of a list; the `Refreshed` event names those objects. All rows are read before any is applied, so a failed or cancelled refresh changes nothing.

Both have async forms. Neither may be called from a hook or a handler while a commit runs (`SPO1085`).

A typical use is the recovery from a version conflict:

```csharp
try
{
    space.CommitChanges();
}
catch (SpoConcurrencyException ex) when (ex.Object is not null)
{
    space.ReloadObject(ex.Object);   // the row as it is now; apply the change again and commit
}
```

Source: `ReloadTests`.

## State readers

| Member | Answer |
|---|---|
| `IsModified` | Is anything waiting for a commit? |
| `ModifiedObjects` | The new, changed, delete-marked, restore-marked and purge-marked objects. A new list on every call, so you may delete while you walk it. |
| `IsModifiedObject(obj)` | Is this object in that list? |
| `IsNewObject(obj)` | Created here and not yet committed. |
| `IsObjectToDelete(obj)` | Marked for delete or purge and not yet committed. |
| `GetPendingIntent(obj)` | What the next commit does with it: `None`, `Insert`, `Update`, `Delete`, `Restore` or `Purge`. |
| `GetOriginalValue(obj, propertyName)` | The value at load or at the last commit. For an unchanged property and for a new object: the current value. |

`GetPendingIntent` answers from the marks and change bits as they are now, and runs no SQL. It does not predict what a commit adds while it runs: the cascade to [owned objects](associations.md), what a hook changes or deletes, and an object a `Committing` handler leaves out. An added or removed many-to-many link changes neither end. Inside a transaction block it answers for the next commit, so an object the block has already inserted is no longer `Insert`, and one it has deleted is `None`.

```csharp
switch (space.GetPendingIntent(order))
{
    case SpoPendingIntent.Delete or SpoPendingIntent.Purge: ConfirmRemoval(order); break;
    case SpoPendingIntent.Insert or SpoPendingIntent.Update: Validate(order); break;
}
```

A property set back to its original value still counts as changed ([Change tracking](tracking.md)). An object this ObjectSpace does not track is `SPO1012`; an unknown property name is an `ArgumentException`.

Source: `RollbackAndStateTests`.

## Sync and async

Every call that touches the database has a sync and an async form, and both do the same. A sync call is real sync code, not async code that is waited for: both forms run one shared core, and in a sync call that core never awaits and never blocks on a task.

A class that overrides only the async form of a commit hook cannot be saved by a sync commit ([Lifecycle hooks](hooks.md)).

### In the browser

A single-threaded browser host cannot block. There every sync member that touches the database is marked unsupported, so the .NET platform analyzer (`CA1416`) warns at build time, and at run time such a call throws `SPO1091`, which names the async form. Use the async forms there. Source: `CancellationTests`, `BrowserPlatformTests`.

## Cancellation

Cancellation is **per call**, not per ObjectSpace. After a cancelled call the ObjectSpace is usable again.

A database call can be cancelled by any of these:

- the token you pass to an async call (it is optional),
- `space.Cancel()`, from any thread or from a hook; with no call in flight it cancels the next database call, once,
- a per-call timeout or a request-aborted token given when the ObjectSpace is opened:

```csharp
using var space = model.OpenObjectSpace(connectionString, new SpoObjectSpaceOptions
{
    Timeout = TimeSpan.FromSeconds(30),          // for each database call, not for the lifetime of the ObjectSpace
    RequestAborted = httpContext.RequestAborted, // the web request went away
});
```

What to expect:

- **Cancellation is seen between statements.** One long statement finishes first on SQLite and in a sync call on PostgreSQL.
- **The database `COMMIT` is not cancellable.** In a commit the last point where a cancellation is seen is just before it. From there the commit runs to its end, and so do the hooks after it.
- A cancelled call throws `OperationCanceledException`. A cancelled commit is rolled back: nothing was written and your changes stay pending for a retry. `CommitCancelled` is raised, never together with `CommitFailed`.
- If the `COMMIT` itself fails, nobody can know whether it reached the database: that is the uncertain-commit error `SPO1014`, after which the ObjectSpace is discarded ([Transactions and concurrency](transactions.md)).
- `space.CancellationToken` is the token of the call in flight, for your own code inside a hook; it is `None` when no call runs.

Source: `CancellationTests`.

## Seeing what it does

`SpoModelBuilder.UseTrace(trace)` sends every statement to your `ISpoTrace`: the operation (get, query, load, insert, update, delete, schema), the entity class, the SQL text, the parameter names and types, the rows and the time. **By default, no parameter values or database error text are logged.** A data layer can opt in to parameter values with redaction, as described in [Diagnostics](diagnostics.md#what-is-never-shown).

- Without a trace, or while its `IsActive` is false, a statement costs one check.
- An exception thrown by the trace never changes the result of a database call. Its type is reported once, on the next call.
- Disposing an ObjectSpace with uncommitted changes leaves one line: how many, and of which classes.
- The Hosting package connects traces to the host's logger. Schema statements and migration spans appear in [Diagnostics](diagnostics.md).

Source: `TraceTests`.

## Not covered

- Blocks on a nested ObjectSpace: refused (`SPO1300`), see [Nested ObjectSpace](nested.md). Transactions that span several commits and row locks are on the [Transactions](transactions.md) page.
- The factory and dependency injection are described in [Data layers](data-layers.md). Nested and non-persistent ObjectSpaces are on their own pages: [Nested ObjectSpace](nested.md), [Non-persistent classes and ObjectSpace](non-persistent.md). The commit result is described [here](commit-result.md).
- An opt-in for searches over pending changes is planned for the developer preview.
