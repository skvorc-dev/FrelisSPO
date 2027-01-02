# Change tracking

<!-- spo-feature: change_tracking -->
Available since `0.1.0-alpha.2`. Current pre-release: `0.1.0-alpha.11`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

Frelis SPO notices a change when a property is set, not by comparing copies of the rows at save time. This page explains what that means for your classes and your code. Examples are copied from the tests named under each one.

## Writing a persistent property

A persistent property is a `[SpoField]` property whose setter calls `SetPropertyValue`: that call stores the value and tells the ObjectSpace what changed. There are two ways to write it, which you can mix freely in one class, and a third for big columns.

**1. With the `field` keyword (the usual style).** `SetPropertyValue(nameof(X), ref field, value)` stores the value, returns `true` only for a real change, and raises `OnChanged` and `PropertyChanged`. An initializer stays after the closing brace:

```csharp
[SpoEntity("6c1e2f3a-4b5d-4e6f-8a7b-9c0d1e2f3a01")]
public partial class CtItem : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
    [SpoField(3)] public byte[]? Data { get => field; set => SetPropertyValue(nameof(Data), ref field, value); }
}
```

Source: `TrackedPropertyGenerationTests.TheFieldKeywordAndTheNoBackingFieldStyleGoThroughTheSetter`.

Use the [guarded getter](security-seams.md#3-field-access-ispofieldaccess) for a value property whose column a read may withhold.

A field of your own works the same way:

```csharp
private string title = "";

[SpoField(1)]
public string Title
{
    get => title;
    set => SetPropertyValue(nameof(Title), ref title, value);
}
```

Use this style when the getter or setter needs your own code. Source: `TypedRowPathTests` (`TrCounted`), `TrackedPropertyGenerationTests.ABackingFieldPassedToSetPropertyValueIsAssignedDirectly`.

When loading and saving, Frelis SPO reads and writes that field directly, but only when the call names this very property (or leaves the name to the compiler) and the field has the property's type. A setter may therefore set a second property first, and a field of another type (an `int` behind an enum property, a `string?` behind a `string`) is fine: such a property is loaded and saved through its getter and setter instead. Source: `SetterRowBindingTests` (`ASetterThatSetsAnotherPropertyFirstRoundTripsBothValues`, `FieldsOfAnotherTypeAndKeywordNamesRoundTrip`).

**2. Without a backing field.** The object keeps the value for you; read it with `GetPropertyValue<T>` and write it with `SetPropertyValue`:

```csharp
[SpoField(2)]
public int? Count
{
    get => GetPropertyValue<int?>(nameof(Count));
    set => SetPropertyValue(nameof(Count), value);
}
```

The value is stored before `OnChanged` and `PropertyChanged` run, so both read the new value from the getter, as in the other styles. Source: `TrackedPropertyGenerationTests.TheFieldKeywordAndTheNoBackingFieldStyleGoThroughTheSetter`, `TrackingCoreTests.NoBackingFieldStyleStoresBeforeOnChangedAndPropertyChanged` and `SetterRowBindingTests.PropertiesWithoutABackingFieldNotifyWithTheNewValueAndRoundTrip`.

**3. Delayed (`[SpoDelayed]`)**: this one is a generated `partial` property. Its value is left out of the default select and loaded on its first read, or with `LoadDelayed` and `LoadDelayedAsync`. A write without a read stores the value and loads nothing; the old value is then unknown, so `GetOriginalValue` is the typed error `SPO1450`, and `Rollback` returns the slot to not loaded. See [delayed and alias properties](delayed-and-alias.md). Source: `DelayedPropertyTests`.

### Associations in the hand-written style

A reference is a stored property and uses the same setter (`SetPropertyValue(nameof(Customer), ref field, value)`). A reference and a collection can also be written without a backing field. The reference keeps its `[SpoField(n)]` number, because it is a column; the collection has none. Lazy loading on first read, the strict mode of `UseExplicitLoading()`, tracking, `OnChanged`, `PropertyChanged` and keeping both ends in step all work in this style.

```csharp
[SpoAssociation("Order-Customer")]
public SpoCollection<Order> Orders => GetCollection<Order>(nameof(Orders));

[SpoField(2), SpoAssociation("Order-Customer")]
public Customer? Customer
{
    get => GetPropertyValue<Customer?>(nameof(Customer));
    set => SetPropertyValue(nameof(Customer), value);
}
```

A reference may keep its target in a backing field (`SetPropertyValue(nameof(Customer), ref customer, value)`): the key stays in generated storage, so the setter sets key, change bit, inverse collection and `PropertyChanged` and then your field; a rollback puts the old target back into the field. Because a plain field cannot load on read, the ObjectSpace fills it when the owner loads (one batched keyed load per property; not in strict mode, where it reads null until `Include` or `Load`), see [associations](associations.md). A `ref` argument that is not a field of the class with the property's type is `SPO0095`. A hand-written navigation that does not call `GetCollection`, `GetPropertyValue` and `SetPropertyValue` for its own property is `SPO0096`. Sources: `HandWrittenAssociationTests` (Generators and Conformance).

### Setter diagnostics

A `[SpoField]` written as a plain auto-property (`{ get; set; }` or `{ get; init; }`) has no setter that can notice a change, so the build refuses it with `SPO0042`. Give it a setter that calls `SetPropertyValue`. A hand-written setter that never calls `SetPropertyValue` for its own property is reported with the same id. Only `[SpoField]` properties are stored, and get-only properties never are. Source: `UntrackedSetterAnalyzerTests` (`AutoPropertyIsReported`, `InitOnlyAutoPropertyIsReported`).

A scalar or [complex value](value-types.md) `[SpoField]` declared `partial` without a setter body produces `SPO0193`. Remove `partial` and use the `field` example above. Complex values use the same call and track changes per mapped member. Delayed fields, associations, collections and `[SpoKeyOf]` keys still support generated bodies.

In an IDE that loads Roslyn code fixes, choose **Use SetPropertyValue in this setter** on `SPO0042` or `SPO0193`.
The action gives an auto-property or a plain `partial` property a `get => field` getter and an explicit tracking setter.
A simple assignment to an existing backing field keeps that field. An `init` accessor becomes `set` and keeps its access
modifier, since materialization needs to write the property after construction. Edit custom setter logic by hand.

## What the setter does

- **Equal values are not changes.** Setting a property to a value equal to the current one does nothing. The comparers are exact: `decimal` by value, not scale (`0.00` and `0` are the same value), `DateTime` by ticks and kind, strings ordinally, `byte[]` by content. So assigning `0` to a stored `0.00` changes nothing and a save writes no row, also for a member of a value type and in a nested ObjectSpace. Source: `DecimalScaleTrackingTests`.
- **A real change is announced first.** Before the value is stored the setter raises `OnChanging` (a method you can override, with the old and the new value) and then `PropertyChanging` (`INotifyPropertyChanging`, which every entity implements); the property still returns its old value. It is a notification, not a veto: put rules in `OnSaving` and reject there. If an override or a listener throws, nothing is stored and no change is tracked. Do not set the same property from it. Source: `PropertyChangingTests` (`AGeneratedEntityNotifiesBeforeAndAfterAChangeThatIsSaved`, `AThrowingOnChangingStoresNothingAndTheNextSaveWritesNoChange`).
- **A real change is remembered.** The setter sets the property's change bit and keeps the value it had before its first change since the object was loaded or last saved. Then it raises `OnChanged` and `PropertyChanged`. A class that does not override `OnChanging` or `OnChanged` pays nothing for them: the calls are skipped and the values are not boxed. Source: `SetterRowBindingTests.AGeneratedClassWithoutAnOnChangedOverrideBoxesNothingOnAChange`.
- **Setting a value back keeps the column dirty.** Once changed, a property stays changed until the next successful save, even if you set its original value again. The save then writes that column with its original value.
- **The sign of a zero of a `double` is not kept.** `-0.0` equals `0.0`, so assigning it over a zero is no change, on every provider, and SQLite stores it as `0.0`.
- **A `byte[]` edited in place is not noticed.** `item.Data[0] = 9` never runs the setter. Assign a new array instead: `item.Data = [9, 2, 3]`. Source: `ChangeTrackingTests.AByteArrayEditedInPlaceIsNotNoticedButANewArrayIs`.
- **Loading is not a change.** While the ObjectSpace fills an object from a row, the setters only store: no change bit, no old value, no event. An object you load and do not touch costs nothing extra and is not written.

## What a commit writes

`CommitChanges` inserts new objects with all their columns. For a loaded object it writes only the columns whose change bit is set, plus the columns Frelis SPO sets itself: `ModifiedAt`, `ModifiedBy`, the `Version`, and on a soft delete `IsDeleted`, `DeletedAt` and `DeletedBy`. An object with no changes writes nothing.

The values Frelis SPO sets itself (audit times and "by" columns, the version, soft delete, a generated `Guid` key) never mark the object as changed and raise no event. The `ObjectSaving` event and `GetOriginalValue` give each changed field with the value it had before its first change next to its current value (see [Events](events.md) and [ObjectSpace](objectspace.md#state-readers)).

### System fields only Frelis SPO fills

On `SPOObject<TKey>` and `SPOBaseObject` the fields Frelis SPO fills (`CreatedAt`, `CreatedBy`, `ModifiedAt`, `ModifiedBy`, `IsDeleted`,
`DeletedAt`, `DeletedBy`, `Version`) and the `Id` have **no public setter**: `order.CreatedAt = …` or `order.Id = …` outside the
entity does not compile. Their setters are `protected`, so the entity's own code can still set them on purpose, for example in a
method that imports existing data:

```csharp
public partial class Order : SPOBaseObject
{
    [SpoField(1)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";

    public void ImportTimes(DateTime createdAt, DateTime modifiedAt)
    {
        CreatedAt = createdAt;   // kept at the insert with KeepSuppliedAuditTimes()
        ModifiedAt = modifiedAt;
    }
}
```

Every property you declare yourself keeps its public setter. Source: `BaseLevelTests.IdAndSystemFieldsOfAFullLevelEntityCannotBeAssignedFromOutsideTheEntity`,
`TheEntitysOwnCodeMaySetItsIdAndSystemFields`.

A value set through a protected setter still passes a second check. Only a save sets `IsDeleted`, `DeletedAt`, `DeletedBy`, `CreatedAt` and
`CreatedBy`: a commit refuses a value the entity's code changed, with `SpoObjectSpaceException` `SPO1083`, before the first statement, and
writes nothing:

- **Soft delete goes through `Delete` only.** Setting `IsDeleted`, `DeletedAt` or `DeletedBy` on a tracked object (a new one included)
  is refused; so is setting `IsDeleted` back to `false` on a row loaded with `IncludeDeleted()`. To make a soft-deleted row live again, call
  [`Restore(obj)`](objectspace.md#deleting-restoring-purging) on the tracked object and commit.
- **Created values never change after the insert.** A changed `CreatedAt` or `CreatedBy` on an object that was already saved is refused.
  `KeepSuppliedAuditTimes()` keeps supplied values at the insert only.
- A value set back to its original is no change, so the object saves again. `ModifiedAt`, `ModifiedBy` and `Version` are not refused:
  the save stamps them over whatever was set (with `KeepSuppliedAuditTimes()` a changed `ModifiedAt` is kept).
- A field that is not a column (soft delete switched off for the class) is not stored and not checked.

Source: `KeyAndSystemFieldReviewTests`.

Only a successful save clears the change bits and the old values. After a failed save, a cancelled save or a version conflict, every value you set, every change bit and every old value stays as it was, so you can fix the cause and save again. The values the failed save set itself are put back. Source: `ChangeTrackingTests.AFailedCommitKeepsValuesBitsAndOldValuesAndSavesAfterTheFix`, `ACancelledCommitKeepsValuesBitsAndOldValuesAndARetrySaves` and `AVersionConflictKeepsValuesBitsAndOldValuesAndARetryAfterReloadSaves`.

## The `Id`

- **Who may set the `Id`.** An entity on `SPOLiteObject<TKey>` has a public `Id` setter: it is the level where the application defines
  its own key. On `SPOObject<TKey>` and `SPOBaseObject` Frelis SPO fills a `Guid` key itself, and a key you choose is given to
  `CreateObject<T>(key)`; the setter is `protected`, for the entity's own code. The rules below hold for every way of setting it.
  Source: `BaseLevelKeyTests.CreateObjectWithAKeyGivesAFullLevelEntityThatKeyAndTheRowMatchesAfterAReload`.
- **A new object's `Id` may change until its first successful save.** Setting it moves the object in the ObjectSpace at once: `GetObjectByKey` finds it under the new `Id`, and the old `Id` is free for another object. If another tracked object of the same class already has the new `Id`, the setter throws and stores nothing. To swap two new objects' `Id`s, go through a free value.

  ```csharp
  var code = space.CreateObject<CtCode>("draft");
  code.Label = "first";
  code.Id = "A";
  space.GetObjectByKey<CtCode>("A");     // the same object
  space.GetObjectByKey<CtCode>("draft"); // null
  ```

  Source: `ChangeTrackingTests.SettingTheIdOfANewObjectReKeysTheMapAtOnceAndFreesTheOldKey`.
- **A failed insert leaves the object new.** Its `Id` can still change, for example after a key clash.
- **After that the `Id` is fixed.** Setting the `Id` of a loaded object, or of one saved once, throws `SPO1072`; setting it after another object was linked to it by a reference throws `SPO1073`. Nothing is changed. The save checks the keys again before it writes anything (`SPO1069`, `SPO1070`).

## One ObjectSpace per object

An object belongs to the ObjectSpace that loaded it or that it was added to. Adding it to another ObjectSpace throws `SPO1074`. A new object deleted before its first save leaves its ObjectSpace and can be added elsewhere.

An object is **not thread-safe**, and neither is its ObjectSpace: use both from one thread at a time.
