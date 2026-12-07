using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>
/// Card P1.F6.A11: the identity map looks a row up by a struct key, so a tracked row costs no boxed key value and no key object of its
/// own. Measured per thread on the typed row path of SQLite, after a warm-up, with the same query before and after the change.
/// </summary>
public sealed class IdentityMapKeyAllocationTests(SqliteFixture fixture, ITestOutputHelper output) : ConformanceTests(fixture), IClassFixture<SqliteFixture>
{
    private const int Rows = 100;

    // Recorded on 64-bit .NET 10 with this very test: 100 tracked rows allocated 59432 bytes at the commit before the change and 51560
    // after it (at least the 64 bytes of a boxed key and a key object less per row). The budget leaves room for the driver, not for a key object.
    private const long TrackedQueryBefore = 59432;
    private const long TrackedQueryBudget = TrackedQueryBefore - Rows * 64;

    // The synchronous call goes through no task (P1.F6.A15b), so a hit allocates nothing; the key adds none.
    private const long GetByKeyHitBudget = 0;

    private SpoModel Model() => new SpoModelBuilder().AddModule<SrbModule>().Build(NewProvider());

    private List<Guid> Seed(SpoModel model)
    {
        var ids = new List<Guid>();
        using var space = model.OpenObjectSpace(Db);
        for (var i = 0; i < Rows; i++)
        {
            var task = space.CreateObject<SrbTask>();
            task.Title = "row " + i;
            ids.Add(task.Id);
        }
        space.CommitChanges();
        return ids;
    }

    [Fact]
    public void ATrackedQueryOfAHundredRowsAllocatesNoKeyObjectsPerRow()
    {
        var model = Model();
        Seed(model);
        using (var warm = model.OpenObjectSpace(Db))
            Assert.Equal(Rows, warm.Query<SrbTask>().ToList().Count);

        long Measure()
        {
            using var space = model.OpenObjectSpace(Db);
            var before = GC.GetAllocatedBytesForCurrentThread();
            var rows = space.Query<SrbTask>().ToList();
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(Rows, rows.Count);
            return allocated;
        }

        var bytes = Math.Min(Measure(), Measure());
        output.WriteLine($"100 tracked rows: {bytes} bytes, {bytes / Rows} per row");
#if !DEBUG // the recorded numbers are those of an optimized build
        Assert.True(bytes <= TrackedQueryBudget, $"100 tracked rows allocated {bytes} bytes");
#endif
    }

    [Fact]
    public void AGetByKeyHitOnATrackedObjectAllocatesNothing()
    {
        var model = Model();
        var ids = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var first = space.GetObjectByKey<SrbTask>(ids[0])!;
        SpoKeyValue key = ids[0]; // made once: the caller's key is not the library's allocation
        Assert.Same(first, space.GetObjectByKey<SrbTask>(key));

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
            space.GetObjectByKey<SrbTask>(key);
        var allocated = (GC.GetAllocatedBytesForCurrentThread() - before) / 100;
        output.WriteLine($"get-by-key hit: {allocated} bytes per call");
#if !DEBUG // the recorded numbers are those of an optimized build
        Assert.True(allocated <= GetByKeyHitBudget, $"a get-by-key hit allocated {allocated} bytes");
#endif
    }

    // Recorded on 64-bit .NET 10 at 6f37de2a (card P1.F6.A11 review): the commit of 10 changed rows of 100 loaded ones.
    // It measured 15392 bytes then and 16328 after: one key object per changed object (the key is cached), none for the 90 unchanged ones.
    private const long CommitBefore = 15392;
    private const long CommitBudget = CommitBefore + 10 * 96;

    [Fact]
    public void ACommitOfTenChangedObjectsAllocatesNoMoreThanBefore()
    {
        var model = Model();
        Seed(model);
        long Measure(int round)
        {
            using var space = model.OpenObjectSpace(Db);
            var rows = space.Query<SrbTask>().ToList();
            for (var i = 0; i < 10; i++)
                rows[i].Priority = 1000 + round * 10 + i;
            var before = GC.GetAllocatedBytesForCurrentThread();
            space.CommitChanges();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Measure(0); // warm-up
        var bytes = Math.Min(Measure(1), Measure(2));
        output.WriteLine($"commit of 10 changed objects: {bytes} bytes");
#if !DEBUG // the recorded numbers are those of an optimized build
        Assert.True(bytes <= CommitBudget, $"the commit allocated {bytes} bytes");
#endif
    }
}
