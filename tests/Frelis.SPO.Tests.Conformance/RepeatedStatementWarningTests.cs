using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public sealed class RepeatedStatementModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LzCustomer.SpoMetadata, LzOrder.SpoMetadata, DlScan.SpoMetadata];
}

/// <summary>
/// The repeated-statement warning (card P1.F5e.3, D-105 (2)): one ObjectSpace that runs the same reading statement more often than the threshold
/// allows gets one trace warning for it, naming the entity and, when the load knows it, the association or the delayed property. A warning only:
/// no call changes. Never a value.
/// </summary>
public abstract class RepeatedStatementWarningTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace _trace = new();

    private const int Count = 50;

    private SpoModel Model(int? threshold = null, bool traced = true, ISpoTrace? trace = null)
    {
        var builder = new SpoModelBuilder().AddModule<RepeatedStatementModule>();
        if (traced)
            builder.UseTrace(trace ?? _trace);
        if (threshold is { } value)
            builder.UseRepeatedStatementThreshold(value);
        return builder.Build(NewProvider());
    }

    private List<string> Warnings() =>
        [.. _trace.Entries.Where(e => e.Id == SpoTraceEvent.RepeatedStatement).Select(e => e.Message!)];

    // Fifty customers with one order each: fifty different targets, so the identity map cannot answer a read of the reference.
    private List<Guid> SeedOrders()
    {
        var ids = new List<Guid>();
        using var space = Open(Model(traced: false));
        for (var i = 0; i < Count; i++)
        {
            var customer = space.CreateObject<LzCustomer>();
            customer.Name = "customer-" + i;
            var order = space.CreateObject<LzOrder>();
            (order.Number, order.Customer) = (i, customer);
            ids.Add(order.Id);
        }
        space.CommitChanges();
        return ids;
    }

    private void SeedScans()
    {
        using var space = Open(Model(traced: false));
        for (var i = 1; i <= 20; i++)
        {
            var scan = space.CreateObject<DlScan>(i);
            (scan.Title, scan.Image, scan.Notes) = ("scan-" + i, [(byte)i], "notes-" + i);
        }
        space.CommitChanges();
    }

    [ConformanceFact]
    [EnglishMessages]
    public void AReferenceLoadedForObjectsLoadedOneByOneWarnsOnceNamingTheEntityAndTheAssociation()
    {
        var ids = SeedOrders();
        using var space = Open(Model());

        foreach (var id in ids)
            Assert.StartsWith("customer-", space.GetObjectByKey<LzOrder>(id)!.Customer.Name, StringComparison.Ordinal);

        var warnings = Warnings();
        // The get by key of an order is repeated too; the load of the customers is the one with a cause.
        var load = Assert.Single(warnings, w => w.Contains("LzOrder.Customer", StringComparison.Ordinal));
        Assert.Contains("'" + LzCustomer.SpoMetadata.ClrName + "'", load, StringComparison.Ordinal);
        Assert.Contains("11 times", load, StringComparison.Ordinal);
        Assert.Contains("Include or Load", load, StringComparison.Ordinal);
        Assert.Equal(2, warnings.Count);
    }

    [ConformanceFact]
    public void ABatchedLoopGivesNoWarning()
    {
        SeedOrders();
        using var space = Open(Model());

        var orders = space.Query<LzOrder>().ToList();
        foreach (var order in orders)
            Assert.StartsWith("customer-", order.Customer.Name, StringComparison.Ordinal); // the first read loads the reference for the whole list

        Assert.Equal(Count, orders.Count);
        Assert.Empty(Warnings());
    }

    [ConformanceFact]
    [EnglishMessages]
    public void ADelayedPropertyReadOnTwentyObjectsOneByOneWarnsOnceNamingTheProperty()
    {
        SeedScans();
        using var space = Open(Model());
        var scans = space.Query<DlScan>().OrderBy(x => x.Id).ToList();

        foreach (var scan in scans)
            Assert.Single(scan.Image!);

        var warning = Assert.Single(Warnings());
        Assert.Contains("DlScan.Image", warning, StringComparison.Ordinal);
        Assert.Contains("LoadDelayed", warning, StringComparison.Ordinal);
        Assert.Contains("delayed property", warning, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void LoadingTheListWithOneStatementGivesNoWarning()
    {
        SeedScans();
        using var space = Open(Model());
        var scans = space.Query<DlScan>().OrderBy(x => x.Id).ToList();

        space.LoadDelayed(scans, x => x.Image);
        foreach (var scan in scans)
            Assert.Single(scan.Image!);

        Assert.Empty(Warnings());
    }

    [ConformanceFact]
    public void TheThresholdIsTheOptionsAndZeroSwitchesTheWarningOff()
    {
        SeedScans();
        foreach (var (threshold, expected) in new[] { (5, 1), (19, 1), (20, 0), (100, 0), (0, 0) })
        {
            _trace.Clear();
            using var space = Open(Model(threshold));
            foreach (var scan in space.Query<DlScan>().OrderBy(x => x.Id).ToList())
                _ = scan.Image;
            Assert.True(expected == Warnings().Count, $"threshold {threshold}: {Warnings().Count} warnings");
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoModelBuilder().UseRepeatedStatementThreshold(-1));
    }

    [ConformanceFact]
    public void AWarningNamesNoValueAndNoKey()
    {
        var ids = SeedOrders();
        using var space = Open(Model());
        foreach (var id in ids)
            _ = space.GetObjectByKey<LzOrder>(id)!.Customer.Name;

        var text = string.Join("\n", Warnings());
        Assert.NotEmpty(text);
        Assert.DoesNotContain("customer-", text, StringComparison.Ordinal);
        foreach (var id in ids)
            Assert.DoesNotContain(id.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceFact]
    public void AWarningChangesNoCallAndAnObjectSpaceCountsForItself()
    {
        SeedScans();
        using (var first = Open(Model()))
            foreach (var scan in first.Query<DlScan>().ToList())
                Assert.NotNull(scan.Image);
        Assert.Single(Warnings());

        // A second ObjectSpace counts from zero: nine more runs are no warning.
        using var second = Open(Model());
        _trace.Clear();
        foreach (var scan in second.Query<DlScan>().OrderBy(x => x.Id).Take(9).ToList())
            Assert.NotNull(scan.Image);
        Assert.Empty(Warnings());
    }

    // Without an active trace nothing is counted: the same loop allocates the same with the warning on and off.
    [ConformanceFact]
    public void WithoutAnActiveTraceTheWatchAllocatesNothing()
    {
        SeedScans();
        var inactive = new RecordingTrace { IsActive = false };
        long Run(int threshold)
        {
            using var space = Open(Model(threshold, trace: inactive));
            var scans = space.Query<DlScan>().OrderBy(x => x.Id).ToList();
            _ = scans[0].Image; // the first run of each statement prepares what it prepares
            var before = GC.GetAllocatedBytesForCurrentThread();
            foreach (var scan in scans)
                _ = scan.Image;
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        // The server drivers allocate a few kilobytes more or less from run to run, so the smallest of three runs is compared, with room for that noise.
        var on = Math.Min(Run(1), Math.Min(Run(1), Run(1)));
        var off = Math.Min(Run(0), Math.Min(Run(0), Run(0)));

        Assert.Empty(inactive.Entries);
        Assert.True(Math.Abs(on - off) < 2_048 + off / 20, $"threshold 1 allocated {on} bytes, threshold 0 allocated {off}");
    }
}
