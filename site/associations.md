# Associations

<!-- spo-feature: associations, lazy_loading -->
Available since `0.1.0-alpha.1`. Current pre-release: `0.1.0-alpha.11`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).
> The declarations on this page need `0.1.0-alpha.3` or later, which replaced the earlier model; see its
> [release notes](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/release-notes/0.1.0-alpha.3.md).

**Status: tested on SQLite and PostgreSQL.** References, collections, one-to-one, many-to-many, aggregated children, lazy and
batched loading, `Include`, `Load`, joins on keys, save order and the delete guard are covered by shared conformance suites that
run on every provider. The design, with its decisions, is in `docs/architecture/associations.md` in the repository.

The first example is the sample (`samples/SpoExample.Module`, built with the solution). The others are the shapes of the test
entities, shortened to the members shown. The tests named after each part are the evidence.

## Declaring associations

An association has a **name**. The two ends carry the same name in `[SpoAssociation("…")]` and are paired by it. Both are
properties: a reference has a setter that calls `SetPropertyValue`, and a collection is a get-only `partial` property (or `GetCollection`) that the source generator implements, so nothing is intercepted at run time.

### A reference and its collection

```csharp
[SpoEntity("3c0a1f7e-5b2d-4e8a-9f61-7d2c4b8e0a15")]
public partial class Customer : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("Order-Customer")] public partial SpoCollection<Order> Orders { get; }
}

[SpoEntity("3c0a1f7e-5b2d-4e8a-9f61-7d2c4b8e0a16")]
public partial class Order : SPOBaseObject
{
    private Customer customer = null!;

    [SpoField(1), SpoAssociation("Order-Customer")]
    public Customer Customer { get => customer; set => SetPropertyValue(nameof(Customer), ref customer, value); }

    [SpoKeyOf(nameof(Customer))] public partial Guid CustomerId { get; }
}
```

- **The reference property is the stored field.** `Customer` is one column that holds the customer's `Id`, named after the
  property (`Customer`; `[SpoColumn]` renames it), with the key type of the target and the nullability of the property
  (`Customer?` is a nullable column). There is no separate foreign-key property to keep in step.
- **`[SpoKeyOf(nameof(Customer))]`** is an optional, read-only view of the stored key, for queries, joins and code that
  only has ids. It reads without loading the customer.
- **The collection** is the other end: the orders whose reference points to the customer. It has no column. A reference
  without a collection is allowed; a collection needs its reference.
- A created schema gives the column a foreign key to the target's `Id` and a plain index by default. A stored reference can set
  `ForeignKey = false` for an [adopted table that has orphan rows](existing-databases.md#associations-on-an-existing-schema).

Sources: `ReferenceColumnTests.AReferenceIsOneColumnWithTheTargetsKeyTypeAndTheNullabilityOfTheProperty`,
`ReferenceColumnTests.AReferenceColumnHasAForeignKeyToTheTargetsIdAndAPlainIndex`,
`ReferenceColumnTests.TheKeyOfEveryTypeIsStoredAndReadBackWithoutLoadingTheTarget`.

### Written by hand

A collection can also be written with `GetCollection`, and a reference without a backing field (`GetPropertyValue` and `SetPropertyValue`); the styles mix freely, also across the two ends of one association. The metadata, the loading and the tracking are the same.

```csharp
[SpoAssociation("Order-Customer")]
public SpoCollection<Order> Orders => GetCollection<Order>(nameof(Orders));

[SpoField(1), SpoAssociation("Order-Customer")]
public Customer? Customer
{
    get => GetPropertyValue<Customer?>(nameof(Customer));
    set => SetPropertyValue(nameof(Customer), value);
}
```

A reference may also keep its target in a backing field of its own; it is filled when its owner loads, see below and [tracking](tracking.md). A setter that passes something else by `ref` (not a field of the class with the property's type) is `SPO0095`. Source: `HandWrittenAssociationTests`.

#### A reference with a backing field

```csharp
private Customer? customer;

[SpoField(1), SpoAssociation("Order-Customer")]
public Customer? Customer
{
    get => customer;
    set => SetPropertyValue(nameof(Customer), ref customer, value);
}
```

The key stays in the storage the generator keeps, so the column, the change bit, the inverse collection and `PropertyChanged` work as for a generated reference; the setter also sets your field. A plain field cannot load on read, so the ObjectSpace fills it when the owner loads: after a query, stream, keyed load or `Include` returns owners, the targets of each such property are loaded with **one** batched keyed load per property (identity map first, so a target that is already tracked costs nothing; chunked by the provider's parameter limit; async calls load async; on a remote ObjectSpace it is one read request per property). Rules:

- One level per batch: the targets are owners too, and their own backing-field references are filled the same way, one batch per property and level; an object is read once per ObjectSpace, so a cycle ends at the first tracked object.
- A target the caller may not read (query filter, grants) is not loaded; the field stays null.
- `UseExplicitLoading()` (strict mode) does not fill it: the field reads null until `Include`, `Load` or `LoadAsync` loads it. Read-only queries fill nothing.
- `OnLoaded` hooks and `ObjectLoaded` events run before the fill and see the field as null.
- Streaming a class with such a property runs in chunks of 100 objects, each filled before it is handed out (as a stream with `Include`); query shapes chunked streaming refuses (paging, projections) are `SPO1013` for such a class.
- Only classes that use this form pay: nothing is added to other classes or objects.

Source: `BackingFieldReferenceTests` (Conformance, local and remote) and `BackingFieldAllocationTests`.

### One-to-one

```csharp
[SpoField(1), SpoAssociation("Passport-Customer", Unique = true)] public Customer Customer { get => field; set => SetPropertyValue(nameof(Customer), ref field, value); } = null!;
```

`Unique = true` on the reference puts a unique index on its column instead of the plain index: at most one passport per
customer. On a class with soft delete the index covers only the rows that are not soft-deleted, so a new passport can be
saved after the old one was soft-deleted (`SchemaIndexTests.ASecondDependentCanBeSavedAfterTheFirstWasSoftDeleted`). The other end, when you declare one, is a collection (with at most one item) or a
second reference. Source: `ReferenceColumnTests.AOneToOneReferenceAllowsOneRowPerTargetInACreatedSchema`.

### A tree

A class may hold both ends of an association with itself: `Parent` and `Children` under one name.

```csharp
private Category? parent;

[SpoField(2), SpoAssociation("Category-Tree")]
public Category? Parent { get => parent; set => SetPropertyValue(nameof(Parent), ref parent, value); }

[SpoAssociation("Category-Tree")] public partial SpoCollection<Category> Children { get; }
```

### Many-to-many

Two collections with one association name, one on each class. There is no reference property and no link class.

```csharp
[SpoEntity("54971faa-f4d9-4bf3-b6e0-358dd3ed229b")]
public partial class Post : SPOBaseObject
{
    [SpoAssociation("Post-Tags")] public partial SpoCollection<Tag> Tags { get; }
}

[SpoEntity("069118fb-01f3-4981-abfa-15c22b02321b")]
public partial class Tag : SPOBaseObject
{
    [SpoAssociation("Post-Tags")] public partial SpoCollection<Post> Posts { get; }
}
```

Frelis SPO generates the link table: named from the model's table prefix and the association name (`PostTags`), with one
column per class holding its `Id`, the pair as primary key and a foreign key per column. Both classes must come from the
same module (`SPO1109`). A link that needs fields of its own is an ordinary class with two references instead.
With change auditing enabled, link additions and removals are recorded. Since `0.1.0-alpha.7`, a non-system audit reader sees these entries only when both endpoint classes pass the [audit read permission rule](audit.md#reading-decrypting-purging-reconstructing-reverting-and-custom-entries).
Sources: `ManyToManyTests.TheLinkTableHasTwoKeyColumnsThePairAsPrimaryKeyAndTwoForeignKeys`,
`ManyToManyTests.EndsInTwoMigrationStreamsFailActivationAndTheErrorNamesTheAssociation`.

### Aggregated: what belongs to its owner

```csharp
[SpoAssociation("Line-Invoice"), SpoAggregated] public partial SpoCollection<InvoiceLine> Lines { get; }
```

`[SpoAggregated]` on a collection says that the lines belong to the invoice; on a reference it says that the target does.
Owned objects are deleted, purged and restored with their owner: see [deleting](#deleting).

Generated and hand-written `EntityMetadata` both snapshot association lists when initialized and expose them as read-only views.

The public `AssociationMetadata.SetValue` and `SetIsLoaded` delegates are generated-code infrastructure.
Use the entity properties and the ObjectSpace loading methods in application code.

## Working with collections

A `SpoCollection<T>` is live: it is the in-memory view of the references, and both ends always agree.

```csharp
customer.Orders.Add(order);      // the same as order.Customer = customer
order.Customer = other;          // the order leaves customer.Orders and joins other.Orders
customer.Orders.Remove(order);   // clears the reference (an optional one)
```

- `Add`, `Remove` and an assignment of the reference are the same change, and it is saved as one update of the key column.
  Sources: `CollectionSyncTests.AssigningTheReferenceIsTheSameMoveAsAddOnTheCollection`,
  `CollectionSyncTests.AMovedChildIsOneUpdateOfTheKeyColumnAndTheReloadedCollectionsMatch`.
- They work on a collection that is not loaded, without loading it; the later load shows the rows plus what was added and
  minus what was removed. Source: `CollectionPendingTests.AddAndRemoveOnACollectionThatIsNotLoadedRunNoStatementAndTheLoadMergesThem`.
- `Remove` of a child whose reference is required is refused (`SPO1108`): assign it to another owner or delete it. From an
  aggregated collection `Remove` deletes the child. Source:
  `CollectionSyncTests.RemovingAChildWhoseReferenceIsRequiredIsRefusedAndNothingIsWritten`.
- The collection of an object that was never saved is loaded and empty.
- `CollectionChanged` is raised for every object that joins or leaves a loaded collection, and `Rollback`, `ReloadObject`,
  `Refresh`, `Restore` and a committed delete keep loaded collections right. Source: `CollectionPendingTests`.
  A commit changes the collections after it has accepted every object, so what a handler edits then is written by the next commit; a
  handler that throws is reported as `SpoAfterCommitException`. Source: `CommitCollectionHandlerTests`.
  A nested commit does the same for the parent's collections, after the merge is accepted. Source: `NestedCollectionHandlerTests`.
- **Many-to-many:** `Add` and `Remove` on either end change both loaded collections and are written as link rows by the next
  commit; adding and then removing the same pair writes nothing. They load the collection first, because only the rows say
  whether a link exists. Sources: `ManyToManyTests.AddOnOneSideShowsOnTheOtherAndTheCommitInsertsOneLinkRow`,
  `ManyToManyTests.RemoveDeletesTheLinkRowAndAddThenRemoveWritesNothing`.

### Creating a child from a business method

`AddNew()` creates the child through the owner's ObjectSpace, links it and returns it. It is `space.CreateObject<T>()` (key, `AfterConstruction`,
company defaults) followed by `Add`, so both ends agree, an aggregated child is saved and deleted with its owner, and a many-to-many link is added.
A method of the owner can also reach the ObjectSpace itself: the protected `ObjectSpace` property of every entity is the ObjectSpace the object belongs to.

```csharp
public partial class Customer : SPOBaseObject
{
    public SpoCollection<Order> Orders => GetCollection<Order>(nameof(Orders));

    public Order StartOrder(int number)
    {
        var order = Orders.AddNew();     // created in this customer's ObjectSpace, linked, returned
        order.Number = number;
        return order;
    }

    public Invoice? Bill()
    {
        if (ObjectSpace is not { } space)   // null: the customer belongs to no ObjectSpace
            return null;
        var invoice = space.CreateObject<Invoice>();
        invoice.Customer = this;
        return invoice;
    }
}
```

- `AddNew` does not load the collection. It works on a generated `partial` collection and on one written with `GetCollection`.
- It is refused for an owner made with `new` (`SPO1193`: there is no ObjectSpace to create the child) and for a read-only owner (`SPO1089`).
- `ObjectSpace` is null for an object made with `new` and for a read-only object. It is not thread-safe and is not kept beyond the
  life of its ObjectSpace. It costs no memory per object: it reads the owner the object already holds.
- On a remote client the child is created locally and goes with the next commit. In a nested ObjectSpace the child belongs to the nested one.
  Sources: `AddNewTests`.

## Loading

**Reading loads.** Reading a reference or a collection that is not loaded loads it: one keyed query through the object's
ObjectSpace. `IsLoaded` on a collection tells whether a read would go to the database.

```csharp
var orders = space.Query<Order>().ToList();
foreach (var order in orders)
    Console.WriteLine(order.Customer.Name);   // 1, 1, 0, 0, … statements
```

- **The second-touch rule.** The objects one query (or one load) returned together are a group. The first read of a property
  loads it for its owner only. The read of the same property of a second object of the group loads it for every object of
  the group that still lacks it, in one statement. A loop over a list therefore runs two keyed queries per property, not one
  per object. An object that a call returned on its own (`GetObjectByKey`, `First`, `FindObject`, `ReloadObject`) loads
  alone. Sources: `LoadGroupTests.ALoopOverTheCollectionsOfAQueriedListRunsTwoKeyedQueries`,
  `LoadGroupTests.ALoopOverTheReferencesOfAQueriedListRunsTwoKeyedQueries`,
  `LoadGroupTests.AnObjectFromGetObjectByKeyLoadsAloneAndAHitDoesNotChangeTheGroup`.
- **`Include` and `Load`** load up front: `Include` (and `ThenInclude`) in the query, `Load` and `LoadAsync` afterwards for
  one object or a list. Each path is one more keyed statement, never a join of everything.
  ```csharp
  var order = space.Query<Order>().Include(o => o.Customer).Single(o => o.Number == 3);
  space.Load(customer, c => c.Orders);
  ```
  Sources: `KeyedLoadTests.AReferenceOfEveryKeyTypeLoadsWithOneKeyedQueryPerPath`,
  `KeyedLoadTests.ThenIncludeIsOneKeyedQueryPerLevelAndNeverAJoin`, `KeyedLoadTests.LoadForAListIsOneKeyedQueryAndMarksEveryOwnerLoaded`.
- **Without blocking:** a lazy read is a sync database call. `await customer.Orders.LoadAsync()` and
  `await space.LoadAsync(order, o => o.Customer)` are the async forms. Source:
  `LazyLoadTests.LoadAsyncLoadsACollectionAndAReferenceWithoutBlocking`.
- **Strict mode.** `new SpoModelBuilder().UseExplicitLoading()` turns lazy loading off for a model: reading what is not
  loaded throws `SpoNavigationNotLoadedException` (`SPO1033`), and `Include`, `Load` and `LoadAsync` still load. Source:
  `LazyLoadTests.StrictModeRefusesTheReadAndIncludeLoadAndLoadAsyncStillWork`.
- **From hooks.** A lazy read is a call of the ObjectSpace like any other. It is allowed from `OnLoaded`, `ObjectLoaded`,
  `OnSaving`, `ObjectSaving` and `OnSavingServer` (there it runs inside the commit's transaction); from `OnLoading` it is
  refused (`SPO1085`). Sources: `LazyLoadTests.ALazyReadInOnLoadedAndInAnObjectLoadedHandlerWorks`,
  `LazyLoadTests.ALazyReadInOnLoadingIsRefused`, `LazyLoadTests.ALazyReadInOnSavingServerRunsInsideTheTransaction`.
- **In a browser host** a sync database call cannot block, so a lazy read is refused with `SPO1091`, which names the async
  way. Source: `LazyLoadTests.InABrowserHostALazyReadIsRefusedAndNamesTheAsyncWay`.
- **Read-only objects** (from a `.ReadOnly()` query) and objects made with `new` belong to no ObjectSpace: they never load
  lazily (`SPO1033`). `Include` in the read-only query loads what is needed. Source:
  `LazyLoadTests.AReadOnlyObjectNeverLoadsLazily`.
- **Soft delete.** A reference loads its target also when the target is soft-deleted; a collection hides soft-deleted
  children unless the query used `IncludeDeleted()`. Source:
  `LazyLoadTests.ASoftDeletedReferenceTargetLoadsAndSoftDeletedChildrenAreHidden`.
- **A query of a collection.** `space.Query(customer, c => c.Orders)` is an `IQueryable` of the children: `Where`, `OrderBy`,
  `Select` and paging run in SQL, and nothing is loaded into the collection. Source:
  `KeyedLoadTests.QueryOfACollectionIsOneStatementOnTheChildTableFilteredByTheReferenceColumn`.

Key lists are parameters, split under the provider's parameter limit; PostgreSQL sends a key list as one array parameter.

## Querying by a reference

Three forms compare the same column with the same statement:

```csharp
space.Query<Order>().Where(o => o.Customer == customer);
space.Query<Order>().Where(o => o.Customer.Id == id);
space.Query<Order>().Where(o => o.CustomerId == id);
```

`o.Customer == null` is an `IS NULL` check. A field of the target (`o.Customer.Name`) is a reference path, read through a
`LEFT JOIN` in the same statement: see [querying](querying.md#reference-paths). Sources: `ReferenceQueryTests.TheThreeFormsCompareTheSameColumnWithTheSameStatement`,
`ReferenceQueryTests.AnEmptyReferenceIsAnIsNullCheck`. A `Join` on keys into a read-only shape works without any association: see
[querying](querying.md#join-on-keys).

## Saving

- **Reference order.** `CommitChanges` writes a target before the rows that refer to it and deletes the referring rows before
  their target. Parent and children may be created in one commit in any order. Sources:
  `SaveOrderTests.ParentAndChildrenAddedInAnyOrderAreSavedInOneCall`,
  `SaveOrderTests.DeletingParentAndChildrenInOneSaveDeletesTheChildrenFirst`.
- **Cycles.** Two new objects may refer to each other when at least one of the references is optional: that reference is
  inserted empty and set by one update in the same transaction. A cycle of only required references is an activation error
  (`SPO1038`). Sources: `DeleteGuardTests.TwoNewObjectsThatReferToEachOtherAreTwoInsertsAndOneUpdate`,
  `SaveOrderTests.ACycleOfRequiredReferencesFailsActivationWithSpo1038`.
- **Foreign keys.** A schema Frelis SPO creates declares a foreign key for each reference, so the database refuses a row
  that refers to nothing (`SPO1029`). Source: `ReferenceColumnTests.AKeyOfARowThatDoesNotExistViolatesTheForeignKey`.

## Deleting

- **A delete never clears a reference.** A soft-deleted target stays readable through every reference to it. Source:
  `DeleteGuardTests.ASoftDeletedTargetIsStillReturnedThroughAReference`.
- **The guard.** A row that goes for good (a delete of a class without soft delete, or a `Purge`) must not be referred to
  by a row that stays. The commit asks the tracked objects first and then the database, with one statement per row, and
  fails with `SpoReferencedObjectException` (`SPO1110`) before the row is deleted; nothing of the commit is written. The
  exception names the referring classes with up to five keys each. Text keys collected from the database are reported in
  ordinal order. Soft-deleted referrers count. Delete the referrers in the same commit, or point them elsewhere, and commit
  again. Sources: `DeleteGuardTests.APurgeOfAReferencedRowIsRefusedByOneStatementThatNamesTheClassesAndFiveKeysEach`,
  `DeleteGuardTests.ReferencedObjectErrorReportsTextKeysInStableOrder`,
  `DeleteGuardTests.AReferrerThatIsMovedAwayInTheSameCommitDoesNotBlock`.
- **A new object that is deleted again.** `Delete` of a new object takes it out of the ObjectSpace at once, so it never
  has a row. A changed or new object that still refers to it makes the commit fail with `SpoReferencedObjectException`
  (`SPO1110`) before any statement, also when the schema declares no foreign key. Point the reference elsewhere and commit
  again. For a key the database generates the code is `SPO1501`. In a child ObjectSpace, a new object of the child itself
  is refused by the merge as `SpoNestedConflictException`. Source:
  `DeleteGuardTests.ANewObjectThatIsDeletedWhileAnotherRefersToItIsRefusedBeforeAnyStatement`.
- **The limit of the guard.** It gives a readable error; the foreign key is what protects against a referrer that another
  connection inserts at the same moment. On an existing schema without foreign keys that race is not covered.
- **Aggregated children go with their owner.** A commit that deletes an owner deletes what it owns first, level by level:
  a soft delete where the owned class has soft delete, a real delete where it has none. Each owned object gets its own
  `OnDeleting` and `OnDeleted`. The commit loads the owned objects it needs itself, in strict mode too. A purge of the owner
  purges them. Source: `AggregatedTests.DeletingAnOwnerDeletesWhatItOwnsTwoLevelsDeepAndLoadsItItself`.
- **The restore rule.** `Restore(owner)` restores the owned objects that were deleted together with it: the ones whose
  `DeletedAt` equals the owner's. A child that was deleted earlier on its own stays deleted. A child of a class without soft
  delete was deleted for real and does not come back. Source:
  `AggregatedTests.RestoringAnOwnerRestoresWhatWasDeletedWithItAndNotWhatWasDeletedBefore`.
- **`Remove` on an aggregated collection deletes the child** at the next commit; `Rollback` puts it back. Moving a child to
  another owner deletes nothing. Sources: `AggregatedTests.RemovingAChildFromAnAggregatedCollectionDeletesItAtTheNextCommit`,
  `AggregatedTests.MovingAChildToAnotherOwnerDeletesNothing`.
- **Many-to-many.** A soft-deleted end keeps its link rows and is hidden from the other side until it is restored. The
  link rows of an object whose row goes are deleted with it and never block the delete. Sources:
  `ManyToManyTests.ASoftDeletedEndIsHiddenFromTheOtherSideAndShownAgainAfterRestore`,
  `ManyToManyTests.AHardDeleteOfEitherEndNeverFailsOnLinkRows`.

## What is not supported

- **A many-to-many association of a class with itself** (`SPO0049` at build time), and a link table with a chosen name or
  extra columns: declare a link class with two references.
- **On SQL Server, a many-to-many association with a string key that is too wide for the link-table index.** Without a declared length a string key uses 900 bytes and a second key can exceed the index limit (`SPO1104`). Declare `[SpoMaxLength(n)]` on the class with a string key so the pair fits. A bounded key works on all three providers. Source: `ManyToManyTests.ALinkWithAStringKeyWorksWhereTheProviderCanIndexThePair`.
- **A collection in a query path** (`Where(o => o.Customer.Orders.Any())`) and the other limits of
  [reference paths](querying.md#reference-paths): `SPO1013`.
- **`Query(parent, collection)` on a many-to-many collection:** `SPO1013`.
- **`ON DELETE` actions.** Frelis SPO declares none; owned objects are deleted by the commit, not by the database.
- **Existing databases.** Frelis SPO adds no foreign key and no index to a table it did not create. `CheckOnly` requires
  the index of each reference column, by name and shape. In tenant or company mode it also checks each generated foreign key by column shape (`ForeignKeyMissing`); a reference with `ForeignKey = false` has none. See [existing databases](existing-databases.md).
- **Composite keys in associations.** Every key is one column.
- **`Include` after a projection.** `Include` works on entity queries only.
