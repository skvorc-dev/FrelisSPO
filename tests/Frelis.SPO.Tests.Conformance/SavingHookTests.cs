using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

// An order with a rule (the total must not pass the limit) and lines that add themselves to the order's total.
[SpoEntity("9d4b5c6e-7f80-4b92-8c1d-2e3f4a5b6c01")]
public partial class SvOrder : SPOBaseObject
{
    [SpoField(1)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
    [SpoField(2)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoField(3)] public int Limit { get => field; set => SetPropertyValue(nameof(Limit), ref field, value); } = 100;
    [SpoField(4)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";

    /// <summary>How often the saving hook ran on this instance.</summary>
    public int Runs { get; private set; }

    protected override void OnSaving(SpoSavingContext save)
    {
        Runs++;
        var changed = new List<string>();
        foreach (var name in save.ChangedProperties)
            changed.Add(name);
        HkTrace.Hit(nameof(OnSaving),
            $"order {Number}:new={save.IsNew}:changes={save.HasChanges}:[{string.Join(',', changed)}]:was={save.Original<int>(nameof(Total))}:now={Total}");
        Note = "checked";
        if (Total > Limit)
            save.Reject("LIMIT", $"Order {Number} is over its limit.");
        if (HkTrace.Space is { } space)
            _ = space.Query<SvOrder>().Count();
    }
}

[SpoEntity("9d4b5c6e-7f80-4b92-8c1d-2e3f4a5b6c02")]
public partial class SvLine : SPOBaseObject
{
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(3)] public bool Counted { get => field; set => SetPropertyValue(nameof(Counted), ref field, value); }

    [SpoField(1), SpoAssociation("SvLine-Order")] public partial SvOrder? Order { get; set; }

    [SpoKeyOf(nameof(Order))] public partial Guid? OrderId { get; }

    /// <summary>A token source the hook cancels, to stop the commit between two passes.</summary>
    public CancellationTokenSource? CancelWhenSaving { get; set; }

    protected override void OnSaving(SpoSavingContext save)
    {
        HkTrace.Hit(nameof(OnSaving), $"line {Amount}");
        if (Amount < 0)
            save.Reject("NEGATIVE", "A line cannot be negative.");
        // Safe to repeat: the line adds itself to the order once.
        if (!Counted && OrderId is not null && Order is { } order)
        {
            order.Total += Amount;
            Counted = true;
        }
        CancelWhenSaving?.Cancel();
    }
}

// Two of these that point at each other never settle: each run changes the partner again.
[SpoEntity("9d4b5c6e-7f80-4b92-8c1d-2e3f4a5b6c03")]
public partial class SvSpin : SPOLiteObject<Guid>
{
    [SpoField(1)] public int Counter { get => field; set => SetPropertyValue(nameof(Counter), ref field, value); }

    public SvSpin? Partner { get; set; }

    public int Runs { get; private set; }

    protected override void OnSaving(SpoSavingContext save)
    {
        Runs++;
        if (Partner is { } partner)
            partner.Counter++;
    }
}

// Both forms: the commit calls the one that matches it.
[SpoEntity("9d4b5c6e-7f80-4b92-8c1d-2e3f4a5b6c04")]
public partial class SvBoth : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Via { get => field; set => SetPropertyValue(nameof(Via), ref field, value); } = "";

    protected override void OnSaving(SpoSavingContext save) => Via = "sync";

    protected override async ValueTask OnSavingAsync(SpoSavingContext save)
    {
        await Task.Yield();
        save.CancellationToken.ThrowIfCancellationRequested();
        Via = "async";
    }
}

// Only the async form, which a sync commit cannot call (the build warns with SPO0044; that is the case under test).
#pragma warning disable SPO0044
[SpoEntity("9d4b5c6e-7f80-4b92-8c1d-2e3f4a5b6c05")]
public partial class SvAsyncOnly : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Via { get => field; set => SetPropertyValue(nameof(Via), ref field, value); } = "";

    protected override async ValueTask OnSavingAsync(SpoSavingContext save)
    {
        await Task.Yield();
        Via = "async";
    }
}
#pragma warning restore SPO0044

// A string key the hook may still set, and a hook that can throw.
[SpoEntity("9d4b5c6e-7f80-4b92-8c1d-2e3f4a5b6c06")]
public partial class SvCode : SPOLiteObject<string>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    protected override void OnSaving(SpoSavingContext save)
    {
        HkTrace.Hit(nameof(OnSaving), $"code {Id}:new={save.IsNew}");
        if (Label == "boom")
            throw new InvalidOperationException("rule failed for " + Id);
        if (Label.StartsWith("rekey:", StringComparison.Ordinal))
            Id = Label["rekey:".Length..];
        Label = Label.ToUpperInvariant();
    }
}

public sealed class SavingHookModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [SvOrder.SpoMetadata, SvLine.SpoMetadata, SvSpin.SpoMetadata, SvBoth.SpoMetadata, SvAsyncOnly.SpoMetadata, SvCode.SpoMetadata, AuditRow.SpoMetadata];
}

// As hand-written metadata is: no row code and no hook mask.
public sealed class MasklessSavingHookModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => new SavingHookModule().Entities.Select(m =>
        new EntityMetadata(m.Id, m.ClrName, m.Properties, m.CreateInstance, m.TableName, m.BaseObject, m.TablePrefix) { Associations = m.Associations });
}

/// <summary>
/// Phases 1 and 2 of a commit (D-78, D-121, card P1.F4.3): the saving hooks run in passes before the transaction, with a pass limit and
/// collected rejections, and every failure leaves the database and the tracking state as they were.
/// </summary>
public abstract class SavingHookTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    // A whole-second clock: the provider wrapper below hides the provider's own timestamp resolution from the model.
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 11, 11, 9, 0, 0, TimeSpan.Zero));
    private int _transactions;

    private SpoModel Model()
    {
        // The commit runs as an async method even when it is called sync, and a list first created inside it would not flow back
        // to the test: create the trace here, in the test's own flow.
        _ = HkTrace.Lines;
        var builder = new SpoModelBuilder().AddModule<SavingHookModule>().UseTimeProvider(_time);
        return builder.Build(new CommitFaultProvider(NewProvider(), onBegin: () => _transactions++));
    }

    private static List<string> Trace => HkTrace.Lines;

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), CultureInfo.InvariantCulture);

    private long Number(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    // ---- The pass ----

    [ConformanceFact]
    public void OnSavingRunsForEveryInsertAndUpdateBeforeTheTransactionAndItsValuesAreSaved()
    {
        var model = Model();
        Guid id;
        using (var space = model.OpenObjectSpace(Db))
        {
            var order = space.CreateObject<SvOrder>();
            id = order.Id;
            order.Number = "A";
            order.Total = 10;
            space.CommitChanges();

            Assert.Equal(["OnSaving:order A:new=True:changes=True:[Number,Total]:was=0:now=10"], Trace);
            Assert.Equal("checked", order.Note);
            Assert.Equal(1, _transactions);
        }

        Assert.Equal("checked", Db.Scalar("SELECT \"Note\" FROM \"SvOrder\""));
        Trace.Clear();
        using (var space = model.OpenObjectSpace(Db))
        {
            var order = space.GetObjectByKey<SvOrder>(id)!;
            order.Total = 25;
            space.CommitChanges();

            // The original value is the loaded one; Note already had the hook's value, so only Total changed.
            Assert.Equal(["OnSaving:order A:new=False:changes=True:[Total]:was=10:now=25"], Trace);
        }

        Assert.Equal(25L, Number("SELECT \"Total\" FROM \"SvOrder\""));
    }

    [ConformanceFact]
    public void AnUnchangedObjectAndAnObjectPendingDeleteGetNoOnSaving()
    {
        var model = Model();
        Guid kept, softDeleted;
        using (var space = model.OpenObjectSpace(Db))
        {
            var svOrder = space.CreateObject<SvOrder>();
            svOrder.Number = "kept";
            kept = svOrder.Id;
            var svOrder2 = space.CreateObject<SvOrder>();
            svOrder2.Number = "soft";
            softDeleted = svOrder2.Id;
            space.CreateObject<SvCode>("hard").Label = "x";
            space.CommitChanges();
        }

        Trace.Clear();
        using (var again = model.OpenObjectSpace(Db))
        {
            _ = again.GetObjectByKey<SvOrder>(kept)!;
            var soft = again.GetObjectByKey<SvOrder>(softDeleted)!;
            soft.Total = 5; // changed and then deleted: still no saving hook
            again.Delete(soft);
            again.Delete(again.GetObjectByKey<SvCode>("hard")!);
            again.CommitChanges();
        }

        Assert.Empty(Trace);
        Assert.Equal(0L, Count("SvCode"));
        Assert.Equal(1L, Number("SELECT count(*) FROM \"SvOrder\" WHERE \"IsDeleted\""));
    }

    [ConformanceFact]
    public void WhatAHookChangesOnItsOwnObjectAsksForNoFurtherRun()
    {
        using var space = Model().OpenObjectSpace(Db);
        var order = space.CreateObject<SvOrder>();
        order.Number = "own";

        space.CommitChanges();

        // The hook set Note on itself; that is not another object's change.
        Assert.Equal(1, order.Runs);
    }

    [ConformanceFact]
    public void AHookRunsAgainWhenAnotherObjectsHookChangedItsObjectAfterItRan()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            // New objects run in the order they were added: the order's hook first, then the line's, which raises the order's total.
            var order = space.CreateObject<SvOrder>();
            order.Number = "A";
            order.Limit = 100;
            var svLine = space.CreateObject<SvLine>();
            svLine.Order = order;
            svLine.Amount = 60;
            space.CommitChanges();

            Assert.Equal(2, order.Runs);
            Assert.Equal(
            [
                "OnSaving:order A:new=True:changes=True:[Number]:was=0:now=0",
                "OnSaving:line 60",
                "OnSaving:order A:new=True:changes=True:[Number,Total,Note]:was=0:now=60",
            ], Trace);
        }

        Assert.Equal(60L, Number("SELECT \"Total\" FROM \"SvOrder\""));
        Assert.Equal(1L, Number("SELECT count(*) FROM \"SvLine\" WHERE \"Counted\""));
    }

    [ConformanceFact]
    public void ARuleIsCheckedAgainstTheValuesOtherHooksLeftSoALateChangeCannotSlipPast()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var order = space.CreateObject<SvOrder>();
        order.Number = "A";
        order.Limit = 100;
        var svLine = space.CreateObject<SvLine>();
        svLine.Order = order;
        svLine.Amount = 150;

        // The order's rule passed in pass 1 (total 0); the line then raised the total, and pass 2 checks the rule again.
        var error = Assert.Throws<SpoCommitRejectedException>(space.CommitChanges);

        Assert.Equal("LIMIT", Assert.Single(error.Rejections).Code);
        Assert.Equal(0L, Count("SvOrder"));
        Assert.Equal(0L, Count("SvLine"));
        Assert.Equal(0, _transactions);
    }

    // ---- Pass limit ----

    [ConformanceFact]
    public void HooksThatNeverSettleStopAtThePassLimitAndNothingIsWritten()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var one = space.CreateObject<SvSpin>();
        var two = space.CreateObject<SvSpin>();
        two.Partner = one;
        one.Partner = two;

        var error = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);

        Assert.Equal(SpoObjectSpaceException.SavingPassLimit, error.Code);
        Assert.Equal("SPO1080", error.Code);
        // Ten passes: both hooks in the first, then one hook per pass, each changing the other object again.
        Assert.Equal(11, one.Runs + two.Runs);
        Assert.Equal(0L, Count("SvSpin"));
        Assert.Equal(0, _transactions);

        // The objects are still tracked as new, with what the hooks did: once the hooks settle, the same commit inserts them.
        (one.Partner, two.Partner) = (null, null);
        space.CommitChanges();
        Assert.Equal(2L, Count("SvSpin"));
        Assert.Equal(one.Counter, Number($"SELECT \"Counter\" FROM \"SvSpin\" WHERE \"Id\" = {Db.GuidLiteral(one.Id)}"));
    }

    [ConformanceFact]
    public void AChainThatSettlesInsideTheLimitIsSaved()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        // Pass 1 runs both; the first is changed behind its hook, so pass 2 runs it once more and nothing changes after that.
        var one = space.CreateObject<SvSpin>();
        space.CreateObject<SvSpin>().Partner = one;

        space.CommitChanges();

        Assert.Equal(2, one.Runs);
        Assert.Equal(1L, Number($"SELECT \"Counter\" FROM \"SvSpin\" WHERE \"Id\" = {Db.GuidLiteral(one.Id)}"));
    }

    // ---- Collected rejections ----

    [ConformanceFact]
    public void EveryRejectionOfThePassIsReportedTogetherAndNothingIsWritten()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var over = space.CreateObject<SvOrder>();
        over.Number = "over";
        over.Total = 500;
        over.Limit = 100;
        var negative = space.CreateObject<SvLine>();
        negative.Amount = -1;
        var fine = space.CreateObject<SvOrder>();
        fine.Number = "fine";
        fine.Total = 1;

        var error = Assert.Throws<SpoCommitRejectedException>(space.CommitChanges);

        Assert.Equal("SPO1081", error.Code);
        Assert.Equal(2, error.Rejections.Count);
        var (first, second) = (error.Rejections[0], error.Rejections[1]);
        Assert.Same(over, first.Entity);
        Assert.Equal((typeof(SvOrder).FullName, (SpoKeyValue)over.Id, "LIMIT", "Order over is over its limit."), (first.EntityName, first.Key, first.Code, first.Message));
        Assert.Same(negative, second.Entity);
        Assert.Equal((typeof(SvLine).FullName, (SpoKeyValue)negative.Id, "NEGATIVE"), (second.EntityName, second.Key, second.Code));
        // The message names the count and the first code, never the application's text.
        Assert.Contains("LIMIT", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("over its limit", error.Message, StringComparison.Ordinal);
        // Every hook of the pass ran, the one behind the rejections too.
        Assert.Equal(1, fine.Runs);
        Assert.Equal(3, Trace.Count);
        Assert.Equal(0L, Count("SvOrder"));
        Assert.Equal(0L, Count("SvLine"));
        Assert.Equal(0, _transactions);
    }

    [ConformanceFact]
    public void AfterARejectionTheObjectsStayTrackedWithTheirChangesAndTheNextCommitSavesThem()
    {
        var model = Model();
        Guid loadedId;
        using (var seed = model.OpenObjectSpace(Db))
        {
            var svOrder = seed.CreateObject<SvOrder>();
            svOrder.Number = "loaded";
            svOrder.Total = 1;
            loadedId = svOrder.Id;
            seed.CommitChanges();
        }

        Trace.Clear();
        _transactions = 0;
        using var space = model.OpenObjectSpace(Db);
        var loaded = space.GetObjectByKey<SvOrder>(loadedId)!;
        loaded.Total = 900;
        var created = space.CreateObject<SvOrder>();
        created.Number = "new";
        created.Total = 5;

        Assert.Throws<SpoCommitRejectedException>(space.CommitChanges);

        // Nothing reached the database, the version did not move, and the new object is still new.
        Assert.Equal(1L, Count("SvOrder"));
        Assert.Equal((1L, 1L), (Number("SELECT \"Total\" FROM \"SvOrder\""), Number("SELECT \"Version\" FROM \"SvOrder\"")));
        Assert.Equal(1L, loaded.Version);
        Assert.Equal(900, loaded.Total);
        Assert.Same(loaded, space.GetObjectByKey<SvOrder>(loadedId));
        Assert.Same(created, space.GetObjectByKey<SvOrder>(created.Id));
        // The value the hook set stays, as a tracked change.
        Assert.Equal("checked", created.Note);

        loaded.Total = 50;
        space.CommitChanges();

        Assert.Equal(2L, Count("SvOrder"));
        Assert.Equal(50L, Number($"SELECT \"Total\" FROM \"SvOrder\" WHERE \"Id\" = {Db.GuidLiteral(loadedId)}"));
        Assert.Equal(2L, loaded.Version);
        Assert.Equal("checked", Db.Scalar($"SELECT \"Note\" FROM \"SvOrder\" WHERE \"Id\" = {Db.GuidLiteral(created.Id)}"));
        // Each attempt ran the hooks: twice for both objects.
        Assert.Equal(4, Trace.Count);
        Assert.Equal(1, _transactions);
    }

    // ---- A hook that throws ----

    [ConformanceFact]
    public void AHooksExceptionPassesUnchangedStopsThePassAndWritesNothing()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var bad = space.CreateObject<SvCode>("a");
        bad.Label = "boom";
        space.CreateObject<SvCode>("b").Label = "later";

        var error = Assert.Throws<InvalidOperationException>(space.CommitChanges);

        Assert.Equal("rule failed for a", error.Message);
        Assert.Equal(["OnSaving:code a:new=True"], Trace); // the hook behind it did not run
        Assert.Equal(0L, Count("SvCode"));
        Assert.Equal(0, _transactions);

        bad.Label = "fixed";
        space.CommitChanges();
        Assert.Equal(2L, Count("SvCode"));
        Assert.Equal("FIXED", Db.Scalar("SELECT \"Label\" FROM \"SvCode\" WHERE \"Id\" = 'a'"));
    }

    [ConformanceFact]
    public void OnSavingMayQueryItsObjectSpace()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<SvOrder>().Number = "calls";
        HkTrace.Space = space;

        // The hook counts the orders through its own ObjectSpace (D-123); the rules for every call are in DeleteAndServerHookTests.
        space.CommitChanges();

        Assert.Equal(1L, Count("SvOrder"));
    }

    // ---- Sync and async ----

    [ConformanceFact]
    public async Task ASyncCommitCallsTheSyncFormAndAnAsyncCommitAwaitsTheAsyncForm()
    {
        var trace = Trace; // created here, so the hooks under the awaited commit write to the same list
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var first = space.CreateObject<SvBoth>();
        space.CommitChanges();
        Assert.Equal("sync", first.Via);

        var second = space.CreateObject<SvBoth>();
        var order = space.CreateObject<SvOrder>();
        order.Number = "sync form only";
        await space.CommitChangesAsync(CancellationToken.None);

        Assert.Equal("async", second.Via);
        Assert.Equal("async", Db.Scalar($"SELECT \"Via\" FROM \"SvBoth\" WHERE \"Id\" = {Db.GuidLiteral(second.Id)}"));
        // A class with only the sync form: the async default calls it.
        Assert.Equal(1, order.Runs);
        Assert.Single(trace);
    }

    [ConformanceFact]
    public async Task AnAsyncOnlyOverrideUnderASyncCommitIsRefusedBeforeAnyHookOfThePassRuns()
    {
        var trace = Trace;
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var order = space.CreateObject<SvOrder>();
        order.Number = "before"; // due in the same pass, ahead of the async-only object
        var asyncOnly = space.CreateObject<SvAsyncOnly>();

        var error = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);

        Assert.Equal(SpoObjectSpaceException.AsyncOnlyHook, error.Code);
        Assert.Equal("SPO1082", error.Code);
        Assert.Contains("SvAsyncOnly", error.Message, StringComparison.Ordinal);
        Assert.Empty(trace);
        Assert.Equal(0, order.Runs);
        Assert.Equal(0L, Count("SvOrder"));
        Assert.Equal(0, _transactions);

        await space.CommitChangesAsync(CancellationToken.None);
        Assert.Equal("async", asyncOnly.Via);
        Assert.Equal(1L, Count("SvAsyncOnly"));
        Assert.Equal(1L, Count("SvOrder"));
    }

    [ConformanceFact]
    public async Task CancellationBetweenTwoPassesStopsTheCommitAndWritesNothing()
    {
        var trace = Trace;
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        using var cancel = new CancellationTokenSource();
        var order = space.CreateObject<SvOrder>();
        order.Number = "A";
        var line = space.CreateObject<SvLine>();
        line.Order = order;
        line.Amount = 5;
        line.CancelWhenSaving = cancel;

        // The line's hook changes the order (so a second pass is due) and cancels; the token is observed before that pass.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CommitChangesAsync(cancel.Token));

        Assert.Equal(1, order.Runs);
        Assert.Equal(2, trace.Count);
        Assert.Equal(0L, Count("SvOrder"));
        Assert.Equal(0, _transactions);

        line.CancelWhenSaving = null;
        await space.CommitChangesAsync(CancellationToken.None);
        Assert.Equal(5L, Number("SELECT \"Total\" FROM \"SvOrder\""));
    }

    // ---- Behind the passes: key rules, the transaction, rollback ----

    [ConformanceFact]
    public void AnIdAHookSetsOnANewObjectIsItsKeyWhenTheRowIsWritten()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            var code = space.CreateObject<SvCode>("draft");
            code.Label = "rekey:final";
            space.CommitChanges();

            Assert.Equal("final", code.Id);
            Assert.Same(code, space.GetObjectByKey<SvCode>("final"));
        }

        Assert.Equal("final", Db.Scalar("SELECT \"Id\" FROM \"SvCode\""));
        using var read = model.OpenObjectSpace(Db);
        Assert.Null(read.GetObjectByKey<SvCode>("draft"));
        Assert.Equal("REKEY:FINAL", read.GetObjectByKey<SvCode>("final")!.Label);
    }

    [ConformanceFact]
    public void AnIdAHookSetsToAKeyAnotherTrackedObjectHoldsIsRefusedAndNothingIsWritten()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<SvCode>("taken").Label = "x";
        space.CreateObject<SvCode>("draft").Label = "rekey:taken";

        Assert.ThrowsAny<Exception>(space.CommitChanges);

        Assert.Equal(0L, Count("SvCode"));
        Assert.Equal(0, _transactions);
    }

    [ConformanceFact]
    public void AFailureInsideTheTransactionRollsBackAndKeepsTheTrackingStateWithTheHooksValues()
    {
        // On the provider itself: the wrapper that counts transactions hides the provider's constraint mapping.
        _ = HkTrace.Lines;
        var model = new SpoModelBuilder().AddModule<SavingHookModule>().Build(NewProvider());
        using (var seed = model.OpenObjectSpace(Db))
        {
            seed.CreateObject<SvCode>("dup").Label = "first";
            seed.CommitChanges();
        }

        Trace.Clear();
        using var space = model.OpenObjectSpace(Db);
        var good = space.CreateObject<SvCode>("good");
        good.Label = "good";
        var clash = space.CreateObject<SvCode>("dup");
        clash.Label = "second";

        Assert.Throws<SpoUniqueViolationException>(space.CommitChanges);

        // The hooks ran, and the transaction was rolled back: the row written before the failure is gone.
        Assert.Equal(2, Trace.Count);
        Assert.Equal(1L, Count("SvCode"));
        Assert.Equal("FIRST", Db.Scalar("SELECT \"Label\" FROM \"SvCode\""));
        // Both objects are still tracked as new, with the values the hooks set.
        Assert.Equal(("GOOD", "SECOND"), (good.Label, clash.Label));
        Assert.Same(good, space.GetObjectByKey<SvCode>("good"));

        clash.Id = "other";
        space.CommitChanges();
        Assert.Equal(3L, Count("SvCode"));
        Assert.Equal("SECOND", Db.Scalar("SELECT \"Label\" FROM \"SvCode\" WHERE \"Id\" = 'other'"));
    }

    [ConformanceFact]
    public void TheObjectSavingEventRunsBehindTheObjectsHookAndWhatItCreatesGetsItsOwnHook()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        // What the handler sees is what the object's own hook left: it runs right behind it, in the saving pass.
        space.ObjectSaving += (_, e) =>
        {
            Trace.Add("event:" + e.Object.GetType().Name + "/" + (e.IsNew ? "Insert" : "Update"));
            if (e.Object is SvOrder)
                space.CreateObject<SvCode>("from-event").Label = "lower";
        };
        space.CreateObject<SvOrder>().Number = "A";

        space.CommitChanges();

        Assert.StartsWith("OnSaving:order A", Trace[0], StringComparison.Ordinal);
        Assert.Equal("event:SvOrder/Insert", Trace[1]);
        // The object the handler created joined the saving passes like one a hook creates (D-123): its own hook upper-cased the label.
        Assert.Contains("event:SvCode/Insert", Trace);
        Assert.Equal("LOWER", Db.Scalar("SELECT \"Label\" FROM \"SvCode\" WHERE \"Id\" = 'from-event'"));
    }

    // ---- The mask decides ----

    [ConformanceFact]
    public void MetadataWithoutAHookMaskRunsNoSavingHook()
    {
        _ = HkTrace.Lines;
        var model = new SpoModelBuilder().AddModule<MasklessSavingHookModule>().Build(NewProvider());
        using var space = model.OpenObjectSpace(Db);
        var order = space.CreateObject<SvOrder>();
        order.Number = "plain";
        order.Total = 500;
        order.Limit = 1;

        space.CommitChanges();

        Assert.Equal(0, order.Runs);
        Assert.Empty(Trace);
        Assert.Equal(1L, Count("SvOrder"));
    }

    [ConformanceFact]
    public void GeneratedMaskNamesTheSavingHooks()
    {
        Assert.Equal(SpoHookMask.OnSaving, SvOrder.SpoMetadata.Hooks);
        Assert.Equal(SpoHookMask.OnSaving | SpoHookMask.OnSavingAsync, SvBoth.SpoMetadata.Hooks);
        Assert.Equal(SpoHookMask.OnSavingAsync, SvAsyncOnly.SpoMetadata.Hooks);
    }
}
