using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>What the hooks of the entities below saw, per test (the flow of one test never meets another's).</summary>
public static class HkTrace
{
    private static readonly AsyncLocal<List<string>?> Current = new();
    private static readonly AsyncLocal<string?> FaultIn = new();
    private static readonly AsyncLocal<ISpoObjectSpace?> SpaceToCall = new();
    private static readonly AsyncLocal<ISpoObjectSpace?> SpaceToCallWhileLoading = new();
    private static readonly AsyncLocal<bool> ChangeInsteadOfRead = new();

    /// <summary>An ObjectSpace that <c>OnLoading</c> calls, to show that it cannot: the row is being read.</summary>
    public static ISpoObjectSpace? SpaceForLoading
    {
        get => SpaceToCallWhileLoading.Value;
        set => SpaceToCallWhileLoading.Value = value;
    }

    /// <summary>Makes <c>OnLoaded</c> change through <see cref="Space"/> instead of reading, to show that it cannot.</summary>
    public static bool Change
    {
        get => ChangeInsteadOfRead.Value;
        set => ChangeInsteadOfRead.Value = value;
    }
    private static readonly AsyncLocal<int> NextCounterId = new();

    public static List<string> Lines => Current.Value ??= [];

    /// <summary>The hook that throws, or null.</summary>
    public static string? Fault
    {
        get => FaultIn.Value;
        set => FaultIn.Value = value;
    }

    /// <summary>An ObjectSpace that <c>OnLoaded</c> calls: a read, which is allowed, or with <see cref="Change"/> a change, which is not.</summary>
    public static ISpoObjectSpace? Space
    {
        get => SpaceToCall.Value;
        set => SpaceToCall.Value = value;
    }

    /// <summary>The <c>Id</c> that <c>AfterConstruction</c> of <see cref="HkCounter"/> assigns, or 0 for none.</summary>
    public static int CounterId
    {
        get => NextCounterId.Value;
        set => NextCounterId.Value = value;
    }

    public static void Hit(string hook, string detail)
    {
        Lines.Add(hook + ":" + detail);
        if (Fault == hook)
            throw new InvalidOperationException("fault in " + hook);
    }
}

[SpoEntity("8c3a4b5d-6e7f-4a81-9b0c-1d2e3f4a5b01")]
public partial class HkCustomer : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("HkOrder-Customer")] public partial SpoCollection<HkOrder> Orders { get; }

    protected override void OnLoading() => HkTrace.Hit(nameof(OnLoading), $"customer:{IsLoading}:{Name}");

    protected override void OnLoaded() => HkTrace.Hit(nameof(OnLoaded), $"customer:{IsLoading}:{Name}");
}

[SpoEntity("8c3a4b5d-6e7f-4a81-9b0c-1d2e3f4a5b02")]
public partial class HkOrder : SPOBaseObject
{
    [SpoField(1)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
    [SpoField(2)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoField(3)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";
    [SpoField(4), SpoAssociation("HkOrder-Customer")] public partial HkCustomer? Customer { get; set; }

    [SpoKeyOf(nameof(Customer))] public partial Guid? CustomerId { get; }

    protected override void AfterConstruction()
    {
        HkTrace.Hit(nameof(AfterConstruction), $"order:{Id != Guid.Empty}:{IsLoading}");
        Number = "NEW";
        Total = 1;
    }

    protected override void OnLoading()
    {
        HkTrace.Hit(nameof(OnLoading), $"order:{IsLoading}:{Number}");
        if (HkTrace.SpaceForLoading is { } space)
            _ = space.Query<HkOrder>().Count();
    }

    protected override void OnLoaded()
    {
        HkTrace.Hit(nameof(OnLoaded), $"order:{IsLoading}:{Number}");
        if (Number == "touch")
            Note = "touched";
        if (HkTrace.Space is { } space)
        {
            if (HkTrace.Change)
                space.CreateObject<HkOrder>();
            else
                HkTrace.Hit("Counted", space.Query<HkOrder>().Count().ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}

[SpoEntity("8c3a4b5d-6e7f-4a81-9b0c-1d2e3f4a5b03")]
public partial class HkCode : SPOLiteObject<string>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    protected override void AfterConstruction()
    {
        HkTrace.Hit(nameof(AfterConstruction), $"code:{Id}");
        Label = "label of " + Id;
    }
}

[SpoEntity("8c3a4b5d-6e7f-4a81-9b0c-1d2e3f4a5b04")]
public partial class HkCounter : SPOLiteObject<int>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    protected override void AfterConstruction()
    {
        HkTrace.Hit(nameof(AfterConstruction), $"counter:{Id}");
        if (HkTrace.CounterId != 0)
            Id = HkTrace.CounterId;
    }
}

[SpoEntity("8c3a4b5d-6e7f-4a81-9b0c-1d2e3f4a5b05")]
public partial class HkBig : SPOLiteObject<long>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    protected override void AfterConstruction() => HkTrace.Hit(nameof(AfterConstruction), $"big:{Id}");
}

// No hook at all: its mask is empty.
[SpoEntity("8c3a4b5d-6e7f-4a81-9b0c-1d2e3f4a5b06")]
public partial class HkPlain : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class HookModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [HkCustomer.SpoMetadata, HkOrder.SpoMetadata, HkCode.SpoMetadata, HkCounter.SpoMetadata, HkBig.SpoMetadata, HkPlain.SpoMetadata];
}

// The same entities on the boxed row path (no generated row code), with the generated hook mask kept.
public sealed class BoxedHookModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => new HookModule().Entities.Select(m =>
        new EntityMetadata(m.Id, m.ClrName, m.Properties, m.CreateInstance, m.TableName, m.BaseObject, m.TablePrefix)
        {
            Associations = m.Associations,
            Hooks = m.Hooks,
            HookSides = m.HookSides,
        });
}

// As hand-written metadata is: no row code and no hook mask.
public sealed class MasklessHookModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => new HookModule().Entities.Select(m =>
        new EntityMetadata(m.Id, m.ClrName, m.Properties, m.CreateInstance, m.TableName, m.BaseObject, m.TablePrefix) { Associations = m.Associations });
}

/// <summary>
/// <c>CreateObject</c> with <c>AfterConstruction</c>, and <c>OnLoading</c>/<c>OnLoaded</c> for every materialized entity (D-78, D-80,
/// card P1.F4.2).
/// </summary>
public abstract class CreateObjectAndLoadHookTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model(bool boxed = false) => boxed
        ? new SpoModelBuilder().AddModule<BoxedHookModule>().Build(NewProvider())
        : new SpoModelBuilder().AddModule<HookModule>().Build(NewProvider());

    private static List<string> Trace => HkTrace.Lines;

    // One customer with two orders and one order without a customer. CreateObject runs AfterConstruction; the trace starts empty behind the seed.
    private (Guid Customer, Guid First) Seed(SpoModel model, string firstNumber = "A-1")
    {
        using var space = model.OpenObjectSpace(Db);
        var customer = space.CreateObject<HkCustomer>();
        customer.Name = "Ann";
        var first = space.CreateObject<HkOrder>();
        first.Number = firstNumber;
        first.Customer = customer;
        var hkOrder = space.CreateObject<HkOrder>();
        hkOrder.Number = "A-2";
        hkOrder.Customer = customer;
        space.CreateObject<HkOrder>().Number = "B-1";
        space.CommitChanges();
        Assert.All(Trace, line => Assert.StartsWith("AfterConstruction:order:", line, StringComparison.Ordinal));
        Trace.Clear();
        return (customer.Id, first.Id);
    }

    // ---- CreateObject and AfterConstruction ----

    [ConformanceFact]
    public void CreateObjectReturnsATrackedNewObjectWithAFilledGuidKeyThatTheNextSaveInserts()
    {
        var model = Model();
        Guid id;
        using (var space = model.OpenObjectSpace(Db))
        {
            var plain = space.CreateObject<HkPlain>();
            id = plain.Id;
            Assert.NotEqual(Guid.Empty, id);
            Assert.Equal(7, id.Version);
            Assert.Same(plain, space.GetObjectByKey<HkPlain>(id));
            plain.Name = "made";
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("made", read.GetObjectByKey<HkPlain>(id)!.Name);
        Assert.Equal(SpoHookMask.None, HkPlain.SpoMetadata.Hooks);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AfterConstructionRunsOnceAfterTheKeyIsSetAndItsValuesAreSaved(bool boxed)
    {
        var model = Model(boxed);
        Guid id;
        using (var space = model.OpenObjectSpace(Db))
        {
            var order = space.CreateObject<HkOrder>();
            id = order.Id;
            // The key was there and the object was not loading when the hook ran.
            Assert.Equal(["AfterConstruction:order:True:False"], Trace);
            Assert.Equal("NEW", order.Number);
            Assert.Same(order, space.GetObjectByKey<HkOrder>(id));
            space.CommitChanges();
            Assert.Single(Trace);
        }

        Assert.Equal("NEW", Db.Scalar("SELECT \"Number\" FROM \"HkOrder\""));
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT \"Total\" FROM \"HkOrder\""), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void AfterConstructionDoesNotRunForALoadedObject()
    {
        var model = Model();
        var (_, first) = Seed(model);

        using var space = model.OpenObjectSpace(Db);
        var order = space.GetObjectByKey<HkOrder>(first)!;

        Assert.Equal("A-1", order.Number);
        Assert.DoesNotContain(Trace, line => line.StartsWith("AfterConstruction", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public void AThrowingAfterConstructionLeavesNothingTracked()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        HkTrace.Fault = "AfterConstruction";

        var error = Assert.Throws<InvalidOperationException>(() => space.CreateObject<HkCode>("X"));
        Assert.Equal("fault in AfterConstruction", error.Message);
        Assert.Throws<InvalidOperationException>(() => space.CreateObject<HkOrder>());

        HkTrace.Fault = null;
        space.CommitChanges();
        Assert.Equal(0L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"HkCode\""), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(0L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"HkOrder\""), System.Globalization.CultureInfo.InvariantCulture));
        // The key is free again: the failed object left the ObjectSpace.
        Assert.Equal("X", space.CreateObject<HkCode>("X").Id);
    }

    [ConformanceFact]
    public void CreateObjectWithAKeySetsItBeforeAfterConstructionForEveryKeyType()
    {
        var model = Model();
        var guid = Guid.CreateVersion7();
        using (var space = model.OpenObjectSpace(Db))
        {
            var code = space.CreateObject<HkCode>("HR");
            var counter = space.CreateObject<HkCounter>(42);
            var big = space.CreateObject<HkBig>(5_000_000_000L);
            var plain = space.CreateObject<HkPlain>(guid);

            Assert.Equal(("HR", 42, 5_000_000_000L, guid), (code.Id, counter.Id, big.Id, plain.Id));
            Assert.Equal(["AfterConstruction:code:HR", "AfterConstruction:counter:42", "AfterConstruction:big:5000000000"], Trace);
            Assert.Same(code, space.GetObjectByKey<HkCode>("HR"));
            Assert.Same(counter, space.GetObjectByKey<HkCounter>(42));
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("label of HR", read.GetObjectByKey<HkCode>("HR")!.Label);
        Assert.NotNull(read.GetObjectByKey<HkCounter>(42));
        Assert.NotNull(read.GetObjectByKey<HkBig>(5_000_000_000L));
        Assert.NotNull(read.GetObjectByKey<HkPlain>(guid));
    }

    [ConformanceFact]
    public void AnEmptyGuidKeyIsFilledAsAddFillsIt()
    {
        using var space = Model().OpenObjectSpace(Db);

        var order = space.CreateObject<HkOrder>(Guid.Empty);

        Assert.NotEqual(Guid.Empty, order.Id);
        Assert.Equal(7, order.Id.Version);
        Assert.Equal(["AfterConstruction:order:True:False"], Trace);
    }

    [ConformanceFact]
    public void ARefusedKeyRunsNoHookAndTracksNothing()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<HkCode>("HR");
        Trace.Clear();

        Assert.Throws<ArgumentException>(() => space.CreateObject<HkCode>(7));               // an int for a string Id
        Assert.Throws<ArgumentException>(() => space.CreateObject<HkCounter>("seven"));       // a string for an int Id
        Assert.Throws<ArgumentException>(() => space.CreateObject<HkCounter>(7L));            // a long for an int Id
        Assert.Throws<ArgumentException>(() => space.CreateObject<HkOrder>("not a guid"));
        Assert.Throws<ArgumentException>(() => space.CreateObject<HkCode>(new SpoKeyValue("a", "b")));
        Assert.Throws<ArgumentException>(() => space.CreateObject<HkCode>("HR"));             // already tracked
        Assert.Equal(SpoObjectSpaceException.KeyRequired,
            Assert.Throws<SpoObjectSpaceException>(() => space.CreateObject<HkCode>(string.Empty)).Code);
        Assert.Throws<ArgumentNullException>(() => space.CreateObject<HkCode>(null!));

        Assert.Empty(Trace);
        space.CommitChanges();
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"HkCode\""), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(0L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"HkCounter\""), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void CreateObjectWithoutAKeyFollowsTheKeyRulesOfAdd()
    {
        using var space = Model().OpenObjectSpace(Db);

        // A string key is never empty (SPO1065): the hook has not run and nothing is tracked.
        Assert.Equal(SpoObjectSpaceException.KeyRequired, Assert.Throws<SpoObjectSpaceException>(() => space.CreateObject<HkCode>()).Code);
        Assert.Empty(Trace);

        // 0 is a valid int key, so a second new object that still has it is a duplicate until the first one gets its Id.
        var first = space.CreateObject<HkCounter>();
        Assert.Equal(0, first.Id);
        Assert.Throws<ArgumentException>(() => space.CreateObject<HkCounter>());
        first.Id = 5;
        var second = space.CreateObject<HkCounter>();
        Assert.Same(first, space.GetObjectByKey<HkCounter>(5));
        Assert.Same(second, space.GetObjectByKey<HkCounter>(0));
    }

    [ConformanceFact]
    public void AnIdAssignedInAfterConstructionIsTheKeyAtOnce()
    {
        using var space = Model().OpenObjectSpace(Db);

        HkTrace.CounterId = 11;
        var first = space.CreateObject<HkCounter>();
        HkTrace.CounterId = 12;
        var second = space.CreateObject<HkCounter>();

        Assert.Equal((11, 12), (first.Id, second.Id));
        Assert.Same(first, space.GetObjectByKey<HkCounter>(11));
        Assert.Same(second, space.GetObjectByKey<HkCounter>(12));
        space.CommitChanges();
        Assert.Equal(2L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"HkCounter\""), System.Globalization.CultureInfo.InvariantCulture));
    }

    // ---- OnLoading and OnLoaded ----

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void GetRunsOnLoadingThenOnLoadedOnceAndNotForTheIdentityMapHit(bool boxed)
    {
        var model = Model(boxed);
        var (_, first) = Seed(model);
        Assert.Equal(!boxed, model.FindEntity(typeof(HkOrder))!.HasRowAccess);
        using var space = model.OpenObjectSpace(Db);

        var order = space.GetObjectByKey<HkOrder>(first)!;

        // Loading: the row is not read yet. Loaded: loading has ended and the values are there.
        Assert.Equal(["OnLoading:order:True:", "OnLoaded:order:False:A-1"], Trace);
        Assert.Same(order, space.GetObjectByKey<HkOrder>(first));
        Assert.Same(order, space.Query<HkOrder>().Single(o => o.Number == "A-1"));
        Assert.Equal(2, Trace.Count);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AQueryRunsTheLoadHooksOncePerMaterializedEntity(bool boxed)
    {
        var model = Model(boxed);
        Seed(model);
        using var space = model.OpenObjectSpace(Db);

        var orders = space.Query<HkOrder>().OrderBy(o => o.Number).ToList();

        Assert.Equal(3, orders.Count);
        // OnLoading runs before each row is read; OnLoaded runs once all rows of the statement are read and tracked, in row order,
        // so it may read through its ObjectSpace (D-83).
        Assert.Equal(
            ["OnLoading:order:True:", "OnLoading:order:True:", "OnLoading:order:True:", "OnLoaded:order:False:A-1", "OnLoaded:order:False:A-2", "OnLoaded:order:False:B-1"],
            Trace);
        _ = space.Query<HkOrder>().ToList();
        Assert.Equal(6, Trace.Count);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void IncludeAndLoadRunTheLoadHooksForTheEntitiesTheyMaterialize(bool boxed)
    {
        var model = Model(boxed);
        var (customerId, first) = Seed(model);

        using (var space = model.OpenObjectSpace(Db))
        {
            var customer = space.Query<HkCustomer>().Include(c => c.Orders).Single();
            Assert.Equal(2, customer.Orders.Count);
            Assert.Equal(1, Trace.Count(l => l == "OnLoaded:customer:False:Ann"));
            Assert.Equal(2, Trace.Count(l => l.StartsWith("OnLoaded:order", StringComparison.Ordinal)));
            Assert.Equal(6, Trace.Count);
        }

        Trace.Clear();
        using (var space = model.OpenObjectSpace(Db))
        {
            var order = space.GetObjectByKey<HkOrder>(first)!;
            space.Load(order, o => o.Customer);
            Assert.Equal(customerId, order.Customer!.Id);
            Assert.Equal(["OnLoading:order:True:", "OnLoaded:order:False:A-1", "OnLoading:customer:True:", "OnLoaded:customer:False:Ann"], Trace);
            space.Load(order.Customer, c => c.Orders);
            // The order already tracked is not loaded again; only the second one is materialized.
            Assert.Equal(6, Trace.Count);
            Assert.Equal("OnLoaded:order:False:A-2", Trace[^1]);
        }
    }

    [ConformanceFact]
    public void AProjectionRunsNoLoadHook()
    {
        var model = Model();
        Seed(model);
        using var space = model.OpenObjectSpace(Db);

        var numbers = space.Query<HkOrder>().OrderBy(o => o.Number).Select(o => o.Number).ToList();

        Assert.Equal(["A-1", "A-2", "B-1"], numbers);
        Assert.Empty(Trace);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void APropertyAssignedInOnLoadedIsATrackedChangeTheNextSaveWrites(bool boxed)
    {
        var model = Model(boxed);
        var (_, first) = Seed(model, firstNumber: "touch");

        using (var space = model.OpenObjectSpace(Db))
        {
            var order = space.GetObjectByKey<HkOrder>(first)!;
            Assert.Equal("touched", order.Note);
            Assert.Equal(string.Empty, Db.Scalar("SELECT \"Note\" FROM \"HkOrder\" WHERE \"Number\" = 'touch'"));
            space.CommitChanges();
        }

        Assert.Equal("touched", Db.Scalar("SELECT \"Note\" FROM \"HkOrder\" WHERE \"Number\" = 'touch'"));
        // The other loaded values were the baseline: nothing else was written.
        Assert.Equal(2L, Convert.ToInt64(Db.Scalar("SELECT \"Version\" FROM \"HkOrder\" WHERE \"Number\" = 'touch'"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceTheory]
    [InlineData("OnLoading", false)]
    [InlineData("OnLoaded", false)]
    [InlineData("OnLoading", true)]
    [InlineData("OnLoaded", true)]
    public void AThrowingLoadHookFailsTheLoadAndTracksNothing(string hook, bool boxed)
    {
        var model = Model(boxed);
        var (_, first) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        HkTrace.Fault = hook;

        Assert.Equal("fault in " + hook, Assert.Throws<InvalidOperationException>(() => space.GetObjectByKey<HkOrder>(first)).Message);
        Assert.Throws<InvalidOperationException>(() => space.Query<HkOrder>().ToList());

        HkTrace.Fault = null;
        Trace.Clear();
        // Not tracked: the next read materializes the object again, with both hooks.
        var order = space.GetObjectByKey<HkOrder>(first)!;
        Assert.Equal(["OnLoading:order:True:", "OnLoaded:order:False:A-1"], Trace);
        order.Note = "still usable";
        space.CommitChanges();
        Assert.Equal("still usable", Db.Scalar("SELECT \"Note\" FROM \"HkOrder\" WHERE \"Number\" = 'A-1'"));
    }

    [ConformanceFact]
    public void OnLoadedMayReadThroughItsObjectSpaceAndNothingElse()
    {
        var model = Model();
        var (_, first) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        HkTrace.Space = space;

        // The row is read and the reader is closed when OnLoaded runs, so a read is a call like any other (D-83, D-123 as amended).
        Assert.NotNull(space.GetObjectByKey<HkOrder>(first));
        Assert.Contains("Counted:3", Trace);

        // A change is still refused, and fails the load: the object is not tracked.
        HkTrace.Change = true;
        using var other = model.OpenObjectSpace(Db);
        HkTrace.Space = other;
        var error = Assert.Throws<SpoObjectSpaceException>(() => other.GetObjectByKey<HkOrder>(first));
        Assert.Equal(SpoObjectSpaceException.HookCallRefused, error.Code);
        HkTrace.Space = null;
        HkTrace.Change = false;
        Assert.NotNull(other.GetObjectByKey<HkOrder>(first));
    }

    [ConformanceFact]
    public void TheObjectSpaceCannotBeCalledFromOnLoading()
    {
        var model = Model();
        var (_, first) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        HkTrace.SpaceForLoading = space;

        var error = Assert.Throws<SpoObjectSpaceException>(() => space.GetObjectByKey<HkOrder>(first));

        // A row is being read on the connection, so OnLoading may make no call at all (D-123).
        Assert.Equal(SpoObjectSpaceException.HookCallRefused, error.Code);
        Assert.Equal("SPO1085", error.Code);
        HkTrace.SpaceForLoading = null;
        Assert.NotNull(space.GetObjectByKey<HkOrder>(first));
    }

    // ---- The mask decides ----

    [ConformanceFact]
    public void MetadataWithoutAHookMaskGetsNoHookCalls()
    {
        var model = new SpoModelBuilder().AddModule<MasklessHookModule>().Build(NewProvider());
        Guid id;
        using (var space = model.OpenObjectSpace(Db))
        {
            var order = space.CreateObject<HkOrder>();
            id = order.Id;
            Assert.Equal(string.Empty, order.Number);
            order.Number = "plain";
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("plain", read.GetObjectByKey<HkOrder>(id)!.Number);
        Assert.Empty(Trace);
    }

    [ConformanceFact]
    public void GeneratedMaskNamesExactlyTheOverriddenHooks()
    {
        Assert.Equal(SpoHookMask.AfterConstruction | SpoHookMask.OnLoading | SpoHookMask.OnLoaded, HkOrder.SpoMetadata.Hooks);
        Assert.Equal(SpoHookMask.OnLoading | SpoHookMask.OnLoaded, HkCustomer.SpoMetadata.Hooks);
        Assert.Equal(SpoHookMask.AfterConstruction, HkCode.SpoMetadata.Hooks);
    }
}
