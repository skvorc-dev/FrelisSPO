# Non-persistent classes and ObjectSpace

<!-- spo-feature: non_persistent_objects -->
Since `0.1.0-alpha.5`

> **Alpha API.** Since `0.1.0-alpha.5`. Both parts are **tested on SQLite**, locally and through the middle-tier remote seam, and in the generator tests; the PostgreSQL and SQL Server wrappers of the same suites compile but were not run for this page. Everything on it is experimental and may still change before the developer preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

Two features share this page because they share one rule: **nothing of it is stored.**

- A **non-persistent class** (`[SpoNonPersistent]`) is a class whose objects behave like entities but never reach the database.
- A **non-persistent ObjectSpace** holds any objects, persistent classes included, and its commit never writes.

For an edit you may cancel and then save into the parent, see [Nested ObjectSpace](nested.md).

## Non-persistent classes

Use `[SpoNonPersistent]` instead of `[SpoEntity]` for a class that has an `Id`, tracking, hooks and change notifications but is only ever in memory: a wizard's state, the parameters of a report, a calculation result.

```csharp
[SpoNonPersistent]
public partial class ReportParameters : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    private Customer? customer;

    [SpoField(2), SpoAssociation("ReportParameters-Customer")]
    public Customer? Customer { get => customer; set => SetPropertyValue(nameof(Customer), ref customer, value); }

    protected override void OnSaving(SpoSavingContext save)
    {
        if (Title.Length == 0)
            save.Reject("PARAMS-TITLE", "A title is needed.");
    }
}
```

The source generator emits the same metadata, factory and tracked setters as for an entity. Create the objects with `space.CreateObject<ReportParameters>()` in any ObjectSpace.

**What runs:**

- Tracking, `PropertyChanged`, `ObjectsChanged`, `ModifiedChanged` and the `IsModified` state, as for any object.
- `AfterConstruction`, and the saving and deleting passes at a commit: `OnSaving`, `OnDeleting`, `OnSaved` and `OnDeleted`, and the `ObjectSaving`, `ObjectSaved`, `ObjectDeleting` and `ObjectDeleted` events. A rejection (`SPO1081`) stops the whole commit, as for an entity.
- `GetObjectByKey` finds an object that is already in the ObjectSpace.
- A nested ObjectSpace merges the object into its parent; only the root runs the rest of the commit.

**What never happens:**

- No table, index, migration or snapshot entry is created, and the class is not in `SpoModel.Entities`.
- No statement, no transaction (a commit that has only such objects does not even open one) and no sequential number. In a transaction block they are accepted at once, with their hooks, because nothing of them is written.
- The commit result and the `Committed` lists do not list them, and audit leaves them out.
- A commit accepts the object: its change marks are cleared and `OnSaved` runs. A deleted object leaves the ObjectSpace.
- `Query<T>`, `FindObject` and `ReloadObject` on the class give `SPO1318`, and a bulk statement on it too: there is nothing to read, unless the application registered a [source](#a-source-for-queries) for the class. `Refresh` and `Rollback` leave a committed object as it was kept.

## A source for queries

A report, the answer of a remote service or a computed list can be shown through the same query API: register one **source** for the class with the model.

```csharp
public sealed class ReportRowSource(IReportService service) : ISpoNonPersistentSource<ReportRow, Guid>
{
    public async ValueTask<IReadOnlyList<ReportRow>> LoadAsync(SpoSourceRequest<ReportRow> request, CancellationToken ct)
    {
        var rows = (await service.RowsAsync(request.Context.UserId, ct))
            .Select(CreateRow).Where(request.ToPredicate());
        if (request.Sort is [{ Property.ClrName: nameof(ReportRow.Total), Descending: var down }])
            rows = down ? rows.OrderByDescending(r => r.Total) : rows.OrderBy(r => r.Total);
        else if (request.Sort.Count > 0)
            throw request.Unsupported("Sort");       // SPO1013: never silently unsorted
        return [.. rows.Skip(request.Skip ?? 0).Take(request.Take ?? int.MaxValue)];
    }

    public async ValueTask<long> CountAsync(SpoSourceRequest<ReportRow> request, CancellationToken ct) =>
        (await service.RowsAsync(request.Context.UserId, ct)).Select(CreateRow).LongCount(request.ToPredicate());

    public async ValueTask<ReportRow?> FindAsync(Guid key, ISpoExecutionContext context, CancellationToken ct) =>
        (await service.RowsAsync(context.UserId, ct)).Where(row => row.Id == key).Select(CreateRow).SingleOrDefault();

    private static ReportRow CreateRow((Guid Id, string Name, decimal Total) data)
    {
        var row = (ReportRow)ReportRow.SpoMetadata.CreateInstance!();
        (row.Id, row.Name, row.Total) = data;
        return row;
    }
}

var model = new SpoModelBuilder().AddModule<ShopModule>().AddNonPersistentSource(new ReportRowSource(service)).Build(provider);
var top = await space.Query<ReportRow>().Where(r => r.Total > 100).OrderByDescending(r => r.Total).Take(10).ToListAsync();
```

**The source applies the filter, the sort and the page.** The library evaluates none of them and never trims a result. A source over a list in memory checks the filter with `request.ToPredicate()` (the same check as [`ToPredicate`](filters.md#checking-one-object-you-hold)); a source that asks another system translates `request.Filter`, for example from `ToJson()`. Sort keys are the class's property metadata, never text from input.

| What the application writes | What the source gets |
|---|---|
| `Where` with a lambda a [`SpoFilter`](filters.md) can express, or with a `SpoFilter` | `Filter`, all conditions ANDed |
| `OrderBy`, `ThenBy` and the descending forms over a stored property, a text sort | `Sort` |
| `Skip`, then `Take` | `Skip`, `Take` |
| `ToList`, `First`, `Single` and the `OrDefault` and async forms, `ToPage`, `FindObject` | `LoadAsync` (`First` and `FindObject` ask for one object, `Single` for two) |
| `Count`, `LongCount`, `Any` | `CountAsync` |
| `GetObjectByKey`, `GetObjectsByKey` (once per key not held), a reference followed to the class | `FindAsync` |

Anything else (`Select`, `GroupBy`, aggregates, `Include`, a `Where` after `Skip`, a count of a page, `IncludeDeleted`) is `SPO1013`; a cursor page, a stream, the SQL text and bulk statements are `SPO1318`.

- What the source returns joins the ObjectSpace as **loaded** objects, tracked by `Id`. An object the ObjectSpace already holds with that `Id` wins and the returned one is dropped; one marked for delete is left out. A nested or non-persistent ObjectSpace copies what its parent holds first, as for any class.
- Nothing is ever stored: a commit runs the hooks and accepts the objects.
- Return new instances with their `Id` set, no more of them than `Take`, each key once, and only of the class. Anything else is `SPO1323`.
- `FindObject` asks for one object. `FindObject` by `Id` answers from the identity map when it holds the object. When the one object a source returns is marked for delete, the answer is null.
- One instance serves every ObjectSpace of the model, from several threads; it must not call back into the ObjectSpace. A source without the sync members answers async calls only (`SPO1324`).
- A source runs **in the process whose model registered it** and nothing about the class goes over the wire. A middle-tier client that queries a class only the server has a source for gets `SPO1318`.
- Nothing that restricts rows or fields can be enforced on a source's objects, and the context a source gets is not trusted to do it. A class that declares a global filter, company ownership, a protected property or a data subject takes no source (`SPO1325` when the model is built). A query filter or field access a data layer registers for the class refuses the call before the source is asked (`SPO1326`).

Experimental. Source: `NonPersistentSourceTests`.

**Rules the generator checks:**

| Code | Rule |
|---|---|
| `SPO0120` | A non-persistent class carries no storage setting: `[SpoSoftDelete]`, `[SpoVersioning]`, `[SpoMapInheritance]`, `[SpoBaseObject]`, `[SpoCompanyOwned]`, `[SpoIndex]`, a `[SpoSequential]` property or a protected-field attribute |
| `SPO0121` | It derives directly from a framework base class, not from a persistent class or another non-persistent one |
| `SPO0122` | No persistent class holds a reference or a collection to it. The other way round (the example above) is allowed and stores nothing: a reference from a non-persistent object to a persistent one does not block its `Id` or its delete |
| `SPO0123` | It does not carry `[SpoEntity]` as well |

The list of analyzer codes is in the [error codes](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/error-codes.md).

Sources: `NonPersistentObjectTests`, `NonPersistentGenerationTests`, `NonPersistentDiagnosticTests`.

## The non-persistent ObjectSpace

A non-persistent ObjectSpace is for a preview, a simulation or a wizard that must show the result of a change without keeping it. It is created in one of three ways:

```csharp
// Linked: reads through an existing ObjectSpace, never writes.
using var preview = space.CreateNonPersistentObjectSpace();
var copy = preview.GetObject(invoice);        // a copy of what `space` holds
copy.Total = 0m;                              // never reaches the database
preview.CommitChanges();                      // accepted in memory only; invoice.Total is unchanged

// From the factory, with the link or without one:
using var linked = factory.CreateNonPersistentObjectSpace(space);
using var alone = factory.CreateNonPersistentObjectSpace();

// For a model with tenants or companies, from a context:
using var forTenant = factory.CreateNonPersistentObjectSpace(context);
```

`SpoModel.CreateNonPersistentObjectSpace()` and `SpoModel.CreateNonPersistentObjectSpace(ISpoExecutionContext)` do the same without a factory. `IsNonPersistent` is true on such an ObjectSpace.

### Linked

A linked one reads through its link **the way a child does**: `GetObject`, `GetObjectByKey` and queries copy what the link holds and read the rest in SQL through the root, with the same translator. Nothing is evaluated on the client. It uses the link's context instance, and a field the context may not read is not copied. Unlike a child:

- `Parent` is null and `IsNested` is false, and **nothing is ever merged into the link**. A change in the preview never shows on the link's objects.
- It is not in the link's list of children: `Cancel()` and disposal of the link do not reach it. A read enters the link's busy guard (the tree is used by one thread at a time).
- After the link is disposed, the next linked read (`GetObjectByKey` of an object not held, a query, `ReloadObject`, `Refresh`) is `SPO1320`. The objects the preview already holds, `CreateObject` and the in-memory commit keep working.
- `ReloadObject` copies the link's current instance again, with no statement. Only an object the link does not hold is read from the database.
- A collection of a copy follows the same chain rule as in a child.

### Not linked

An ObjectSpace with no link has **no database**: only the objects created in it exist. `GetObjectByKey` finds those, and a query, a load or a reload of an object it does not hold is `SPO1319`. Typed row access and the trace are off. The factory form without arguments, and `SpoModel.CreateNonPersistentObjectSpace()`, use the empty execution context, so a model in tenant or company mode refuses them: pass an `ISpoExecutionContext` (checked as for a persistent ObjectSpace: a tenant, a current company, a sealed context when security is on) or a link. A data layer that is resolved at run time has no model without a target, so it needs a link (`SPO1175`).

### The commit

`preview.CommitChanges()` runs the saving passes with `IsInMemoryCommit` true on the hook contexts (`SpoSavingContext`, `SpoDeletingContext`), accepts the changes in memory so `IsModified` is false again, runs `OnSaved` and `OnDeleted`, raises `ObjectSaved`, `ObjectDeleted`, `Committed` (with the local lists), `ObjectsChanged` and `ModifiedChanged`, and returns `SpoCommitResult.Empty`. A hook that calls a service or creates records of its own checks `IsInMemoryCommit` first ([Lifecycle hooks](hooks.md)).

- It sends no statement, opens no transaction and takes no lock. It assigns no number, runs no server hook, no write gate and no system-field stamps, and cascades nothing; the delete guard does not run.
- A rejection (`SPO1081`) stops it and leaves `IsModified` true.
- A delete is in memory only: the object leaves the preview, even a soft-delete class. The next query through the link copies the object again.
- `Rollback` is local. A nested child of a preview merges into the preview and writes nothing; its commit is a nested commit (`IsNestedCommit`), not an in-memory one.
- Many-to-many links changed in the preview are accepted in memory, and its collections show them.

### What a non-persistent ObjectSpace cannot do

`ExecuteInTransaction`, `GetForUpdate`, `ExecuteUpdate`, `ExecuteDelete`, `ExecuteSql` and the number administration (`AcceptSuppliedNumbers`, `SetNextNumber`, `CheckNumbers`) give `SPO1321` and send nothing. On a remote link the remote refusal comes first. The ObjectSpace is local: on a middle-tier client it never calls the server.

**Files are not wired.** A non-persistent ObjectSpace cannot stage or read files today. The planned rule is that it can stage and read, never store.

Sources: `NonPersistentSpaceTests`, `NestedWiringTests` (`TheFactoryMakesANonPersistentObjectSpaceLinkedOrWithoutALink`, `ANonPersistentObjectSpaceWithoutALinkTakesTheTenantAndCompanyOfAContext`, `BlocksLocksAndNumberAdministrationAreTypedErrorsInAChildAndInAPreview`, `ANotGrantedFieldStaysNotGrantedInTheCopyAndIsNeverPartOfAMerge`), the isolation matrix rows of `IsolationMatrixTests`.

See also: [Nested ObjectSpace](nested.md), [ObjectSpace](objectspace.md), [Lifecycle hooks](hooks.md).
