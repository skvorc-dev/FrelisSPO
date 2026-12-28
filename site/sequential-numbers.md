# Sequential numbers

<!-- spo-feature: sequential_numbers -->
Available since `0.1.0-alpha.3`. Current pre-release: `0.1.0-alpha.10`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

A sequential number is a property that the save fills with the next number of a series: 1, 2, 3, with no gap from a failed save. You declare it with `[SpoSequential]`; Frelis SPO keeps one counter per series in its own table and assigns the number inside the transaction of the commit. Examples below are taken from the tests named under each one.

## Declare a number

Put `[SpoSequential]` on an `int`, `long`, `int?` or `long?` property. A value of `0` or `null` means "no number yet"; assigned numbers start at 1.

```csharp
[SpoEntity("9f4b5c63-4d5e-4f70-b182-8c9d0e1f2a01")]
public partial class Invoice : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string DeviceCode { get => field; set => SetPropertyValue(nameof(DeviceCode), ref field, value); } = "";
    [SpoField(2)] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); }
    [SpoField(3)] public int Status { get => field; set => SetPropertyValue(nameof(Status), ref field, value); }

    // One series per device and year; the number comes when the invoice is finalized.
    [SpoField(4), SpoSequential(SeriesBy = new[] { nameof(DeviceCode), nameof(Year) }, AssignWhen = nameof(IsFinalized))]
    public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    // One series for the whole class; the number comes with the insert.
    [SpoField(5), SpoSequential]
    public int? Ticket { get => field; set => SetPropertyValue(nameof(Ticket), ref field, value); }

    public bool IsFinalized => Status == 2;
}
```

Source: `SequentialAssignTests` (the entity `SaInvoice`).

- **`SeriesBy`** names zero to four stored, non-nullable properties of the same class: `string`, `bool`, `int`, `long`, `Guid`, `DateOnly` or an enum. Each combination of their values is a series with its own counter. Without `SeriesBy` the class has one series.
- **`AssignWhen`** names a `bool` property that says whether the object gets its number now. It is read in memory when the commit assigns numbers and need not be stored. Without it the number is assigned when the object is inserted.
- The build reports a wrong declaration (`SPO0062` to `SPO0068`): a wrong property type, an unknown or nullable series field, more than four series fields, an `AssignWhen` that is not a `bool` property.

A model with a sequential property has the counter table `spo_sequence` (with the application's table prefix) and, per sequential property, a unique index over the series fields and the number that covers the rows whose number is set. See [Migrations](#migrations) for a database under migrations.

## When a number is assigned

The commit assigns numbers inside its transaction, after the rows of the commit are locked for server hooks and before `OnSavingServer` runs. So a server hook can read the number, for example to build a formatted document number, and a hook that refuses the save rolls the counter back with everything else.

```csharp
var first = space.CreateObject<Invoice>();
(first.DeviceCode, first.Year, first.Status) = ("DEV1", 2026, 2);
var second = space.CreateObject<Invoice>();
(second.DeviceCode, second.Year, second.Status) = ("DEV1", 2026, 2);
space.CommitChanges();
// first.Number == 1, second.Number == 2; the next commit continues with 3.
```

Source: `SequentialAssignTests.NumbersAreOneTwoThreeInTheOrderOfTheCommitAndTheNextCommitContinues`.

- An object takes part when the commit inserts or updates it, its number is not set, and its `AssignWhen` is true (or it has none). A number that is set is never taken away, also when `AssignWhen` later becomes false.
- Objects of one series get their numbers in the order of the commit; one statement per series takes all of them.
- The first use of a series continues behind the highest number stored in the table, so a table that already has numbers goes on from them.
- Series values are always parameters, and two values that differ are two series, whatever characters they hold.

## The number is the save's

Only a save assigns the number, and an assigned number never changes.

- Setting a number on a new object, giving a stored object a number by hand, or changing an assigned number fails the commit with `SpoObjectSpaceException` `SPO1124`, before anything is written. Setting the value back to what it was is not a change.
- Once the number is assigned, its series fields are frozen: changing one fails the commit with `SPO1125`. Before the number is assigned they are free, also in the commit that assigns it.
- A server hook reads the number and cannot change it or its series fields.

```csharp
invoice.Year = 2028;                       // the number of this invoice is assigned
// CommitChanges throws SpoObjectSpaceException, Code "SPO1125"; nothing was saved.
invoice.Year = 2027;                       // back to what it was
space.CommitChanges();                     // saves the other changes
```

Source: `SequentialRuleTests.ASeriesFieldIsFrozenOnceTheNumberIsAssigned`.

## What "no gap" covers

A commit that fails after its numbers were assigned (a constraint, a refusing hook, a cancellation, a lock that could not be had) rolls the counter back with the transaction. The numbers leave the objects again, and the next successful commit takes the same numbers. The same holds for a block of `ExecuteInTransaction` that is rolled back.

Source: `SequentialRuleTests.ARejectingServerHookTakesTheNumberOffAndTheNextCommitGetsIt`, `InsideABlockTheNumberShowsAndAnOuterRollbackTakesItOffWithoutAGap`.

What it does **not** cover:

- **A hard delete** (`Purge`) removes the row; its number stays unused and the counter never steps back. An application that must never lose a number uses soft delete, whose rows keep their number in the unique index, or refuses the delete in a hook.
- **Imported numbers** (below) are stored as given; holes between them stay holes.
- **A number is used once per series.** A number of a soft-deleted row is not free again.

## The cost: savers of one series wait

The counter row of a series stays locked until the transaction ends. Two saves into the same series therefore run one after the other; saves into different series do not wait for each other on these counters. That is the price of numbers without a gap. A property with one series for the whole class makes every save of that class wait for the one before it.

A saver that waits longer than the lock wait gets `SpoLockTimeoutException`; nothing of it was written and its numbers are not used. See [Transactions and concurrency](transactions.md) for the lock wait and for blocks with `Retries`.

Source: `SequentialConcurrencyTests`.

## Administrative calls

From audit level `Changes` on, starting a series, importing numbers and repairing counters record an audit entry in the
same transaction as the change. [Sequential number audit](audit.md#sequential-numbers)

These three calls change or inspect counters. A counter only ever moves upward. Without tenant mode, company mode or a write gate, the application decides who may call them. With any of them, a call from an ObjectSpace that is not a system ObjectSpace needs every write gate to allow it (`ISpoWriteGate.CheckAdministration`, asked with `SpoOperation.AdministerNumbers`); otherwise it fails with `SPO1176` and changes nothing. In tenant and company mode each call works on the series of the ObjectSpace's own tenant and company. Audit comes with a later step.

### Start a series at a number

```csharp
space.SetNextNumber(Invoice.NumberSeries("DEV1", 2026), 1235);
// The next finalized invoice of DEV1 in 2026 gets 1235.
```

`NumberSeries(…)` is a generated static helper of the entity class, one per sequential property, with one parameter per series field. The call fails with `SPO1127` when a stored row of the series already has that number or a higher one, or the counter is already at or past it.

Source: `SequentialAdminTests.SetNextNumberStartsAnEmptySeriesAndOnlyMovesUpward`.

### Save numbers that come from elsewhere

```csharp
using (space.AcceptSuppliedNumbers())
{
    var imported = space.CreateObject<Invoice>();
    (imported.DeviceCode, imported.Year, imported.Status, imported.Number) = ("DEV1", 2026, 2, 10);
    var fresh = space.CreateObject<Invoice>();
    (fresh.DeviceCode, fresh.Year, fresh.Status) = ("DEV1", 2026, 2);
    space.CommitChanges();
    // imported.Number == 10; fresh.Number == 11; the counter is 12.
}
```

Inside the scope a new object keeps the number it brings. The commit raises the counter past the highest supplied number of the series and numbers the other objects behind it. A supplied number below the counter fills a hole; only the unique index guards it, so a number that is in use is a `SpoUniqueViolationException` that names the index.

Source: `SequentialAdminTests.InsideTheScopeSuppliedNumbersAreStoredAndTheOthersGoOnBehindThem`.

### Check and repair counters

```csharp
var check = space.CheckNumbers<Invoice>(i => i.Number);
foreach (var entry in check.Entries)
{
    // entry.SeriesValues, entry.HighestNumber, entry.NextNumber, entry.State
}
if (check.HasCountersBehind)
    space.CheckNumbers<Invoice>(i => i.Number, repair: true);
```

`CheckNumbers` compares every counter with the highest stored number of its series (soft-deleted rows count). It lists the counters that are behind their numbers, and the series that have numbers and no counter yet (`StartsOnFirstUse`, which is not an error). With `repair: true` it raises every counter that is behind; it never lowers one. An all-tenants system ObjectSpace refuses the call with `SPO1172`, with or without `repair`: counters are per tenant.

Source: `SequentialAdminTests.CheckNumbersReportsACounterBehindAndASeriesWithoutOneAndRepairRaisesOnlyWhatIsBehind`.

## Migrations

In a database under migrations, Frelis SPO's own stream creates the counter table; the application writes no migration for it. The application's migration creates the unique index of each number, like any other index:

- **Adding the attribute:** `CreateUniqueIndex` over the series columns and the number, with the condition "the number is set". On a table whose rows hold a number twice within a series it fails closed with `SPO1126`, which names the index; make the data unique first.
- **Changing `SeriesBy`:** `DropIndex`, `CreateUniqueIndex` for the new columns, and `ResetSequence(entityId, fieldNumber)`, which deletes the counters of that property so that every series starts again behind its highest stored number.
- **Removing the attribute:** `DropIndex` and `ResetSequence`.

The replay check (see [Migrations](migrations.md)) tells you when an index is missing or differs.

Source: `SequentialMigrationTests`, `SequenceSchemaTests`.

## What stays the application's

Frelis SPO gives the number. Three things around it are business rules and stay in the application:

- **The format.** A document number such as `2026-DEV1-000123` is built by the application, for example in `OnSavingServer`, from the number and the series fields.
- **Yearly resets.** There is no reset call. A series per year is a `Year` series field, as in the example above: the first invoice of 2027 is in a new series and gets 1. The application sets `Year` (from the document date, the fiscal year, whatever its rule is) before the number is assigned.
- **Fiscal and legal rules.** Which documents are numbered, when a number becomes final, and what happens to a cancelled document are the application's decisions; `AssignWhen` and soft delete are the tools.

## Limits

- The number and its series fields are in the same table as the class; a series field cannot be nullable or a reference.
- A text series field with a case-insensitive collation is not supported: two values that differ only in case would be two series and one index entry. On SQL Server a text series field needs `[SpoMaxLength]`.
- The values of the series fields of one object make a key of at most 440 characters without tenant or company mode, 432 with either mode, and 424 with both (`SPO1123`).
- The tenant and, for company-owned classes, the company scope are part of the counter key. Each scope has its own series; an ordinary class in company mode shares the empty-company series. Sources: `TenantIsolationTests.EachTenantHasItsOwnSeriesOfSequentialNumbersStartingAtOne`, `CompanyCounterTests`.
