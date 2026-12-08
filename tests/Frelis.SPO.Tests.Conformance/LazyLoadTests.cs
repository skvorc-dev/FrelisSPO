using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>What the hooks of <see cref="LzOrder"/> do in the running test.</summary>
public static class LzScript
{
    private static readonly AsyncLocal<List<string>?> Current = new();
    private static readonly AsyncLocal<string?> TouchIn = new();

    /// <summary>What the hooks and the provider wrapper recorded, in order.</summary>
    public static List<string> Log => Current.Value ??= [];

    /// <summary>The hook that reads the order's customer (a lazy read), or null for none.</summary>
    public static string? Touch
    {
        get => TouchIn.Value;
        set => TouchIn.Value = value;
    }

    public static void Reset()
    {
        Current.Value = [];
        TouchIn.Value = null;
    }
}

[SpoEntity("6f2e3b01-4c8d-4e6f-9a71-7c3d4e5f6a01")]
public partial class LzCustomer : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("LzOrder-Customer")] public partial SpoCollection<LzOrder> Orders { get; }
}

[SpoEntity("6f2e3b01-4c8d-4e6f-9a71-7c3d4e5f6a02")]
public partial class LzOrder : SPOBaseObject
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2), SpoAssociation("LzOrder-Customer")] public partial LzCustomer Customer { get; set; }

    [SpoKeyOf(nameof(Customer))] public partial Guid CustomerId { get; }

    // Each hook reads the customer when the test names it: a lazy read from inside a call of the ObjectSpace.
    private void TouchFrom(string hook)
    {
        if (LzScript.Touch == hook)
            LzScript.Log.Add($"{hook}:{Customer.Name}");
    }

    protected override void OnLoading() => TouchFrom(nameof(OnLoading));

    protected override void OnLoaded() => TouchFrom(nameof(OnLoaded));

    protected override void OnSaving(SpoSavingContext save) => TouchFrom(nameof(OnSaving));

    protected override void OnSavingServer(SpoSavingContext save) => TouchFrom(nameof(OnSavingServer));
}

public sealed class LazyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LzCustomer.SpoMetadata, LzOrder.SpoMetadata];
}

/// <summary>
/// Lazy loading for one owner (D-83, card P1.F5c.4a): reading an unloaded reference or collection loads it with one keyed query; where
/// that is allowed and where it is not; strict mode; the async forms.
/// </summary>
public abstract class LazyLoadTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private List<string> Log => LzScript.Log;

    private SpoModel Model(bool explicitLoading = false, Action? beforeCommit = null)
    {
        var builder = new SpoModelBuilder().AddModule<LazyModule>();
        if (explicitLoading)
            builder = builder.UseExplicitLoading();
        // The wrapper records, in order: the start of a transaction, every statement that reads rows, every write.
        return builder.Build(CommitFaultProvider.Wrap(NewProvider(), beforeCommit: beforeCommit,
            onQuery: q => Log.Add("query:" + q.Table.Name), onBegin: () => Log.Add("begin"), onWrite: w => Log.Add(w.Split(':')[0])));
    }

    private int Queries(string table) => Log.Count(l => l == "query:" + table);

    private sealed record Seeded(Guid Ann, Guid Bob, Guid First);

    // Ann has orders 1, 2 and a soft-deleted order 4; Bob, who is soft-deleted himself, has order 3.
    private Seeded Seed(SpoModel model)
    {
        LzScript.Reset();
        Guid annId, bobId, firstId;
        using (var space = Open(model))
        {
            var ann = space.CreateObject<LzCustomer>();
            ann.Name = "Ann";
            var bob = space.CreateObject<LzCustomer>();
            bob.Name = "Bob";
            LzOrder? first = null;
            foreach (var (number, customer) in new[] { (1, ann), (2, ann), (3, bob), (4, ann) })
            {
                var order = space.CreateObject<LzOrder>();
                (order.Number, order.Customer) = (number, customer);
                first ??= order;
            }
            space.CommitChanges();
            space.Delete(space.Query<LzOrder>().Single(o => o.Number == 4));
            space.Delete(bob);
            space.CommitChanges();
            (annId, bobId, firstId) = (ann.Id, bob.Id, first!.Id);
        }
        LzScript.Reset();
        return new(annId, bobId, firstId);
    }

    private static int[] Numbers(IEnumerable<LzOrder> orders) => [.. orders.Select(o => o.Number).Order()];

    // ---- Reading loads, once ----

    [ConformanceFact]
    public void ReadingAnUnloadedReferenceRunsOneKeyedQueryAndASecondReadRunsNone()
    {
        Db.ServerSharesTheTestFlow = true; // in remote mode the server's copies of the hooks run under this test's script
        var model = Model();
        var data = Seed(model);
        using var space = Open(model);
        var order = space.GetObjectByKey<LzOrder>(data.First)!;
        Log.Clear();

        Assert.Equal("Ann", order.Customer.Name);
        Assert.Equal(["query:LzCustomer"], Log);
        Assert.Equal("Ann", order.Customer.Name);
        Assert.Same(space.GetObjectByKey<LzCustomer>(data.Ann), order.Customer); // through the identity map
        Assert.Single(Log);
    }

    [ConformanceFact]
    public void ReadingAnUnloadedCollectionRunsOneKeyedQueryAndASecondReadRunsNone()
    {
        var model = Model();
        var data = Seed(model);
        using var space = Open(model);
        var ann = space.GetObjectByKey<LzCustomer>(data.Ann)!;
        Assert.False(ann.Orders.IsLoaded);
        Log.Clear();

        Assert.Equal(2, ann.Orders.Count); // the soft-deleted order 4 is hidden
        Assert.Equal(["query:LzOrder"], Log);
        Assert.True(ann.Orders.IsLoaded);
        Assert.Equal([1, 2], Numbers(ann.Orders));
        Assert.Contains(ann.Orders[0], ann.Orders);
        Assert.All(ann.Orders, o => Assert.Same(ann, o.Customer)); // both ends, with no further statement
        Assert.Single(Log);
    }

    [ConformanceFact]
    public void ASoftDeletedReferenceTargetLoadsAndSoftDeletedChildrenAreHidden()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);

        var third = space.Query<LzOrder>().Single(o => o.Number == 3);
        Assert.Equal("Bob", third.Customer.Name); // Bob is soft-deleted; a reference that read as null would look like a broken row
        Assert.True(third.Customer.IsDeleted);

        var ann = space.Query<LzCustomer>().Single(c => c.Name == "Ann");
        Assert.Equal([1, 2], Numbers(ann.Orders));
    }

    [ConformanceFact]
    public void TheFirstReadShowsTheRowsPlusWhatWasAddedMinusWhatWasRemovedWhileNotLoaded()
    {
        var model = Model();
        var data = Seed(model);
        using var space = Open(model);
        var ann = space.GetObjectByKey<LzCustomer>(data.Ann)!;
        var bob = space.Query<LzCustomer>().IncludeDeleted().Single(c => c.Name == "Bob");
        var one = space.Query<LzOrder>().Single(o => o.Number == 1);
        var created = space.CreateObject<LzOrder>();
        created.Number = 9;
        ann.Orders.Add(created);
        bob.Orders.Add(one); // for Ann a removal
        Log.Clear();

        Assert.Equal([2, 9], Numbers(ann.Orders)); // one read, one keyed query
        Assert.Equal(["query:LzOrder"], Log);
    }

    [ConformanceFact]
    public async Task LoadAsyncLoadsACollectionAndAReferenceWithoutBlocking()
    {
        var model = Model();
        var data = Seed(model);
        await using var space = Open(model);
        var ann = (await space.GetObjectByKeyAsync<LzCustomer>(data.Ann))!;
        Log.Clear();

        await ann.Orders.LoadAsync(CancellationToken.None);
        Assert.True(ann.Orders.IsLoaded);
        Assert.Equal([1, 2], Numbers(ann.Orders));
        await ann.Orders.LoadAsync(); // loaded: nothing to do
        Assert.Equal(["query:LzOrder"], Log);

        var third = await space.Query<LzOrder>().SingleAsync(o => o.Number == 3, CancellationToken.None);
        Log.Clear();
        await space.LoadAsync(third, o => o.Customer, CancellationToken.None);
        Assert.Equal(["query:LzCustomer"], Log);
        Assert.Equal("Bob", third.Customer.Name);
        Assert.Single(Log);

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var bob = third.Customer;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bob.Orders.LoadAsync(cancelled.Token));
        Assert.False(bob.Orders.IsLoaded);
    }

    // ---- From inside a call: hooks and handlers ----

    [ConformanceFact]
    public void ALazyReadInOnLoadedAndInAnObjectLoadedHandlerWorks()
    {
        var model = Model();
        var data = Seed(model);
        LzScript.Touch = "OnLoaded";
        using (var space = Open(model))
        {
            // The rows of the statement are read before OnLoaded runs, so the read is a call like any other.
            var orders = space.Query<LzOrder>().OrderBy(o => o.Number).ToList();
            Assert.Equal(["OnLoaded:Ann", "OnLoaded:Ann", "OnLoaded:Bob"], Log.Where(l => l.StartsWith("OnLoaded", StringComparison.Ordinal)));
            Assert.Equal(3, orders.Count);
            Assert.NotNull(space.GetObjectByKey<LzOrder>(data.First));
        }

        LzScript.Reset();
        using var other = Open(model);
        var seen = new List<string>();
        other.ObjectLoaded += (_, e) =>
        {
            if (e.Object is LzOrder order)
                seen.Add(order.Customer.Name);
        };
        Assert.NotNull(other.GetObjectByKey<LzOrder>(data.First));
        Assert.Equal(["Ann"], seen);
    }

    [ConformanceFact]
    public void ALazyReadInOnLoadingIsRefused()
    {
        var model = Model();
        var data = Seed(model);
        using var space = Open(model);
        var order = space.GetObjectByKey<LzOrder>(data.First)!; // loaded, its customer not
        LzScript.Touch = "OnLoading";

        // ReloadObject runs OnLoading on the tracked object, whose reference holds a key: the row is being read, so nothing may be called.
        var error = Assert.Throws<SpoObjectSpaceException>(() => space.ReloadObject(order));

        Assert.Equal("SPO1085", error.Code);
        Assert.Equal(SpoObjectSpaceException.HookCallRefused, error.Code);
    }

    [ConformanceFact]
    public void ALazyReadInOnSavingAndInAnObjectSavingHandlerWorks()
    {
        var model = Model();
        var data = Seed(model);
        using var space = Open(model);
        var order = space.GetObjectByKey<LzOrder>(data.First)!;
        order.Number = 11;
        LzScript.Touch = "OnSaving";
        Log.Clear();

        space.CommitChanges();

        // Before the transaction: the lazy read, then the transaction with the update.
        Assert.Equal(["query:LzCustomer", "OnSaving:Ann", "begin", "update LzOrder"], Log);

        var second = space.Query<LzOrder>().Single(o => o.Number == 2);
        using var other = Open(model);
        var loaded = other.GetObjectByKey<LzOrder>(second.Id)!;
        loaded.Number = 22;
        var seen = new List<string>();
        other.ObjectSaving += (_, e) => seen.Add(((LzOrder)e.Object).Customer.Name);
        LzScript.Touch = null;
        other.CommitChanges();
        Assert.Equal(["Ann"], seen);
    }

    [ConformanceFact]
    public void ALazyReadInOnSavingServerRunsInsideTheTransaction()
    {
        var model = Model();
        var data = Seed(model);
        using var space = Open(model);
        var order = space.GetObjectByKey<LzOrder>(data.First)!;
        order.Number = 11;
        LzScript.Touch = "OnSavingServer";
        Log.Clear();

        space.CommitChanges();

        Assert.Equal(["begin", "query:LzCustomer", "OnSavingServer:Ann", "update LzOrder"], Log);
    }

    [ConformanceFact]
    public void AReadFromOutsideEveryHookWhileACallRunsIsConcurrentUse()
    {
        LzOrder? order = null;
        var codes = new List<string?>();
        // The provider wrapper calls back in the middle of the commit: first on the commit's own thread, outside every hook, then
        // from a second thread. Neither is a hook's call, so neither may use the ObjectSpace.
        var model = Model(beforeCommit: () =>
        {
            codes.Add(Record.Exception(() => order!.Customer) is SpoObjectSpaceException here ? here.Code : null);
            var task = Task.Run(() => Record.Exception(() => order!.Customer));
            codes.Add(task.GetAwaiter().GetResult() is SpoObjectSpaceException there ? there.Code : null);
        });
        var data = Seed(model);
        codes.Clear();
        using var space = Open(model);
        order = space.GetObjectByKey<LzOrder>(data.First)!;
        order.Number = 11;

        space.CommitChanges();

        Assert.Equal(["SPO1010", "SPO1010"], codes);
        Assert.Equal("Ann", order.Customer.Name); // afterwards the read works
    }

    // ---- Where reading does not load ----

    [ConformanceFact]
    public void StrictModeRefusesTheReadAndIncludeLoadAndLoadAsyncStillWork()
    {
        var model = Model(explicitLoading: true);
        var data = Seed(model);
        using var space = Open(model);
        var order = space.GetObjectByKey<LzOrder>(data.First)!;
        var ann = space.GetObjectByKey<LzCustomer>(data.Ann)!;
        Log.Clear();

        Assert.Equal("SPO1033", Assert.Throws<SpoNavigationNotLoadedException>(() => order.Customer).Code);
        Assert.Equal("SPO1033", Assert.Throws<SpoNavigationNotLoadedException>(() => ann.Orders.Count).Code);
        Assert.Empty(Log); // nothing ran that the code did not ask for

        space.Load(order, o => o.Customer);
        Assert.Equal("Ann", order.Customer.Name);
        ann.Orders.LoadAsync().GetAwaiter().GetResult(); // asked for by name
        Assert.Equal([1, 2], Numbers(ann.Orders));
        using var other = Open(model);
        Assert.Equal(2, other.Query<LzCustomer>().Include(c => c.Orders).Single(c => c.Id == data.Ann).Orders.Count);
    }

    [ConformanceFact]
    public void AReadOnlyObjectNeverLoadsLazily()
    {
        var model = Model();
        var data = Seed(model);
        using var space = Open(model);

        var order = space.Query<LzOrder>().ReadOnly().Single(o => o.Id == data.First);
        var customer = space.Query<LzCustomer>().ReadOnly().Single(c => c.Id == data.Ann);
        Log.Clear();

        // It belongs to no ObjectSpace, so nothing can load for it: Include in the read-only query is the way.
        Assert.Throws<SpoNavigationNotLoadedException>(() => order.Customer);
        Assert.Throws<SpoNavigationNotLoadedException>(() => customer.Orders.Count);
        Assert.Empty(Log);
        var included = space.Query<LzOrder>().ReadOnly().Include(o => o.Customer).Single(o => o.Id == data.First);
        Assert.Equal("Ann", included.Customer.Name);
    }

    [ConformanceTheory]
    [InlineData("en", "is disposed")]
    [InlineData("de", "ist freigegeben")]
    [InlineData("hr", "je zatvoren")]
    [InlineData("es", "se ha liberado")]
    public void AnObjectWhoseObjectSpaceIsDisposedSaysThatTheObjectSpaceIsGone(string culture, string expected)
    {
        var model = Model();
        var data = Seed(model);
        LzOrder order;
        LzCustomer ann;
        using (var space = Open(model))
        {
            order = space.GetObjectByKey<LzOrder>(data.First)!;
            ann = space.GetObjectByKey<LzCustomer>(data.Ann)!;
        }

        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var error = Assert.Throws<SpoNavigationNotLoadedException>(() => order.Customer);
            Assert.Equal("SPO1033", error.Code);
            Assert.Contains(expected, error.Message, StringComparison.Ordinal);
            Assert.Contains(expected, Assert.Throws<SpoNavigationNotLoadedException>(() => ann.Orders.Count).Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [ConformanceFact]
    public async Task InABrowserHostALazyReadIsRefusedAndNamesTheAsyncWay()
    {
        var model = Model();
        var data = Seed(model);
        await using var space = Open(model);
        var order = (await space.GetObjectByKeyAsync<LzOrder>(data.First))!;
        var ann = (await space.GetObjectByKeyAsync<LzCustomer>(data.Ann))!;
        ((SpoObjectSpace)space).IsBrowserHost = true;
        Log.Clear();

        // A lazy read is a sync database call; the only thread of a browser host cannot wait for it.
        var error = Assert.Throws<SpoObjectSpaceException>(() => order.Customer);
        Assert.Equal("SPO1091", error.Code);
        Assert.Contains("LoadAsync", error.Message, StringComparison.Ordinal);
        Assert.Equal("SPO1091", Assert.Throws<SpoObjectSpaceException>(() => ann.Orders.Count).Code);
        Assert.Empty(Log);

        // The async forms are the way there.
        await ann.Orders.LoadAsync();
        await space.LoadAsync(order, o => o.Customer);
        Assert.Equal("Ann", order.Customer.Name);
        Assert.Equal(2, ann.Orders.Count);
    }
}
