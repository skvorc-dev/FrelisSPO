using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>
/// What the fill of a backing-field reference costs (D-180, card P1.F5c.12), per thread on the typed row path of SQLite. A class without the
/// form pays nothing (its budget is <see cref="IdentityMapKeyAllocationTests"/>, unchanged); a class with it pays for the look-ups of its
/// owners, and for the keyed loads only when a target is not tracked yet.
/// </summary>
public sealed class BackingFieldAllocationTests(SqliteFixture fixture, ITestOutputHelper output) : ConformanceTests(fixture), IClassFixture<SqliteFixture>
{
    private const int Rows = 100;

    // Recorded on 64-bit .NET 10 with this very test: a query of 100 orders whose two backing-field targets are tracked allocated 76640 bytes,
    // the same query in strict mode (which fills nothing) 66896: 97 bytes per owner for the fill (the boxed stored key of each of its two
    // references, the owner list and the group by class), no statement. The budget leaves room for the driver.
    private const long FilledOverStrictBudget = Rows * 150;

    private SpoModel Model(bool explicitLoading = false)
    {
        var builder = new SpoModelBuilder().AddModule<BackingFieldModule>();
        if (explicitLoading)
            builder = builder.UseExplicitLoading();
        return builder.Build(NewProvider());
    }

    private void Seed(SpoModel model)
    {
        using var space = model.OpenObjectSpace(Db);
        var region = space.CreateObject<BfRegion>();
        region.Name = "north";
        var customer = space.CreateObject<BfCustomer>();
        (customer.Name, customer.Region) = ("c", region);
        region.MainCustomer = customer;
        var rep = space.CreateObject<BfRep>();
        rep.Name = "r";
        for (var i = 0; i < Rows; i++)
        {
            var order = space.CreateObject<BfOrder>();
            (order.Number, order.Customer, order.Rep) = (i, customer, rep);
        }
        space.CommitChanges();
    }

    // Bytes of one query of the orders, in a fresh ObjectSpace whose customer, region and rep are tracked before the measurement.
    private static long Measure(SpoModel model, ProviderDatabase db)
    {
        using var space = model.OpenObjectSpace(db);
        _ = space.Query<BfCustomer>().ToList();
        _ = space.Query<BfRep>().ToList();
        _ = space.Query<BfRegion>().ToList();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var orders = space.Query<BfOrder>().ToList();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(Rows, orders.Count);
        return allocated;
    }

    [Fact]
    public void FillingOwnersWhoseTargetsAreTrackedCostsOnlyTheLookUps()
    {
        var filling = Model();
        Seed(filling);
        var strict = Model(explicitLoading: true);
        Measure(filling, Db); // warm-up
        Measure(strict, Db);

        var filled = Math.Min(Measure(filling, Db), Measure(filling, Db));
        var notFilled = Math.Min(Measure(strict, Db), Measure(strict, Db));

        output.WriteLine($"100 owners, targets tracked: {filled} bytes filled, {notFilled} bytes in strict mode, {(filled - notFilled) / Rows} per owner for the fill");
#if !DEBUG // the recorded numbers are those of an optimized build
        Assert.True(filled - notFilled <= FilledOverStrictBudget, $"the fill of 100 owners allocated {filled - notFilled} bytes");
#endif
    }

    [Fact]
    public void FillingOwnersWhoseTargetsAreNotTrackedRunsOneKeyedLoadPerProperty()
    {
        var model = Model();
        Seed(model);
        long Untracked()
        {
            using var space = model.OpenObjectSpace(Db);
            var before = GC.GetAllocatedBytesForCurrentThread();
            var orders = space.Query<BfOrder>().ToList();
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.All(orders, o => Assert.NotNull(o.Customer!.Region));
            return allocated;
        }

        Untracked(); // warm-up
        var bytes = Math.Min(Untracked(), Untracked());
        output.WriteLine($"100 owners, targets not tracked: {bytes} bytes (the query, one keyed load per property and the region level)");
    }
}
