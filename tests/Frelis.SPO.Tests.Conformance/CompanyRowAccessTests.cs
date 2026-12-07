using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Typed rows and the statement cache for company-owned classes (card P1.F6.3, D-107, D-88): the hidden company column is a slot written on
/// insert, the keyed statements carry the active companies as parameters behind the key, and the cached get-by-key is shared by every context
/// with the same number of active companies. Every suite runs in verify mode, so each cache hit here is also rendered cold and compared.
/// </summary>
public abstract class CompanyRowAccessTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000006ca");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000006cb");
    private static readonly Guid CompanyC = new("0195f3a0-0000-7000-8000-0000000006cc");

    private readonly RecordingTrace trace = new();

    private ISpoObjectSpaceFactory Factory(int? cacheSize = null, int? batchSize = 100)
    {
        var definition = new SpoModelBuilder().AddModule<CompanyModeModule>().UseCompanyMode().UseTrace(trace).Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        return SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o =>
        {
            o.BatchSize = batchSize;
            if (cacheSize is { } size)
                o.StatementCacheSize = size;
        }));
    }

    private static SpoStatementCache Cache(ISpoObjectSpaceFactory factory) => ((SpoObjectSpaceFactory)factory).Layer(null).Model.StatementCache!;

    // An ObjectSpace whose current company is the first; the others are active too.
    private static ISpoObjectSpace Open(ISpoObjectSpaceFactory factory, Guid current, params Guid[] alsoActive) =>
        factory.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(b =>
            {
                b.UserId = "alice";
                b.CurrentCompanyId = current;
                foreach (var company in alsoActive)
                    b.ActiveCompanyIds.Add(company);
            }),
        });

    private IReadOnlyList<string> Statements(SpoTraceOperation? operation = null) =>
        [.. trace.Entries.Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command is { } c && (operation is null || c.Operation == operation)).Select(e => e.Command!.Sql)];

    // Company A holds customers 1 and 2, company B 11 and 12, company C 21.
    private static void Seed(ISpoObjectSpaceFactory factory)
    {
        foreach (var (company, at, count) in new[] { (CompanyA, 1, 2), (CompanyB, 11, 2), (CompanyC, 21, 1) })
        {
            using var space = Open(factory, company);
            for (var i = 0; i < count; i++)
                space.CreateObject<CmCustomer>(at + i).Name = $"c{at + i}";
            space.CommitChanges();
        }
    }

    private int CompanyRows(Guid company) =>
        Convert.ToInt32(Db.Scalar($"SELECT COUNT(*) FROM \"CmCustomer\" WHERE \"CompanyId\" = {Db.GuidLiteral(company)}"), System.Globalization.CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void TwoContextsWithAsManyCompaniesShareOneEntryAndNeverSeeEachOthersRows()
    {
        using var factory = Factory();
        Seed(factory);
        var cache = Cache(factory);

        for (var round = 0; round < 3; round++)
        {
            using (var a = Open(factory, CompanyA))
            {
                Assert.Equal("c1", a.GetObjectByKey<CmCustomer>(1)?.Name);
                Assert.Null(a.GetObjectByKey<CmCustomer>(11)); // company B's row, read with a warm entry
            }
            using (var b = Open(factory, CompanyB))
            {
                Assert.Equal("c11", b.GetObjectByKey<CmCustomer>(11)?.Name);
                Assert.Null(b.GetObjectByKey<CmCustomer>(1));
            }
        }
        // One company each: one entry, made by the first read and hit by every other one. The boxed path would count as uncacheable.
        Assert.Equal((11L, 1L, 0L), (cache.Hits, cache.Misses, cache.Uncacheable));
    }

    [ConformanceFact]
    public void AListOfAnotherLengthGetsAnotherEntryAndReadsTheRowsOfEachActiveCompany()
    {
        using var factory = Factory();
        Seed(factory);
        var cache = Cache(factory);

        using (var one = Open(factory, CompanyA))
            Assert.Null(one.GetObjectByKey<CmCustomer>(21));
        Assert.Equal(1, cache.Misses);
        using (var two = Open(factory, CompanyA, CompanyC))
        {
            Assert.Equal("c21", two.GetObjectByKey<CmCustomer>(21)?.Name); // the second company's row
            Assert.Equal("c1", two.GetObjectByKey<CmCustomer>(1)?.Name);
            Assert.Null(two.GetObjectByKey<CmCustomer>(11));
        }
        Assert.Equal((2L, 2L), (cache.Hits, cache.Misses));
        using (var other = Open(factory, CompanyB, CompanyC))
        {
            Assert.Equal("c11", other.GetObjectByKey<CmCustomer>(11)?.Name); // two companies again: the same entry
            Assert.Null(other.GetObjectByKey<CmCustomer>(2));
        }
        Assert.Equal((4L, 2L, 0L), (cache.Hits, cache.Misses, cache.Uncacheable));
    }

    [ConformanceFact]
    public void ListsReadTheRowsOfTheActiveCompaniesOnly()
    {
        using var factory = Factory();
        Seed(factory);
        using var space = Open(factory, CompanyB, CompanyC);
        Assert.Equal([11, 12, 21], space.Query<CmCustomer>().OrderBy(c => c.Id).Select(c => c.Id).ToList());
        Assert.Equal(["c11", "c12", "c21"], space.Query<CmCustomer>().OrderBy(c => c.Id).ToList().Select(c => c.Name));
    }

    [ConformanceFact]
    public void AHundredNewCompanyOwnedObjectsGoInBucketedStatementsEachWithItsOwnCompany()
    {
        using var factory = Factory();
        using (var space = Open(factory, CompanyA, CompanyB))
        {
            for (var i = 1; i <= 100; i++)
            {
                var customer = space.CreateObject<CmCustomer>(i);
                customer.Name = $"n{i}";
                if (i % 2 == 0)
                    space.SetCompanyOf(customer, CompanyB); // every second row in the other active company
            }
            trace.Clear();
            Assert.Equal(100, space.CommitChanges().Inserted.Count);
        }

        Assert.Single(Statements(SpoTraceOperation.Insert)); // one statement of 100 rows, not 100
        Assert.Equal((50, 50), (CompanyRows(CompanyA), CompanyRows(CompanyB)));
        using var b = Open(factory, CompanyB);
        Assert.Equal(50, b.Query<CmCustomer>().Count());
        Assert.All(b.Query<CmCustomer>().ToList(), c => Assert.Equal(0, c.Id % 2));
    }

    [ConformanceFact]
    public void ABatchSizeOfOneWritesTheSameRowsAsTheDefault()
    {
        foreach (var size in new int?[] { 1, null })
        {
            using var factory = Factory(batchSize: size);
            using (var space = Open(factory, CompanyA, CompanyB))
            {
                for (var i = 1; i <= 7; i++)
                {
                    var customer = space.CreateObject<CmCustomer>(i);
                    customer.Name = $"n{i}";
                    if (i > 4)
                        space.SetCompanyOf(customer, CompanyB);
                }
                space.CommitChanges();
            }
            Assert.Equal((4, 3), (CompanyRows(CompanyA), CompanyRows(CompanyB)));
            Db.Execute("DELETE FROM \"CmCustomer\"");
        }
    }

    [ConformanceFact]
    public void TheStatementsAreTheSameWithTheCacheOnAndOff()
    {
        IReadOnlyList<string> Run(int? cacheSize)
        {
            using var factory = Factory(cacheSize);
            Seed(factory);
            trace.Clear();
            for (var round = 0; round < 2; round++)
            {
                using var space = Open(factory, CompanyA, CompanyC);
                var one = space.GetObjectByKey<CmCustomer>(1)!;
                Assert.Null(space.GetObjectByKey<CmCustomer>(11));
                one.Name = $"r{round}";
                space.CreateObject<CmCustomer>(100 + round).Name = "new";
                space.CommitChanges();
                Assert.Equal(4, space.Query<CmCustomer>().Count()); // 1, 2, 21 and the new row; the one of round 0 is deleted
                space.Delete(space.GetObjectByKey<CmCustomer>(100 + round)!);
                space.CommitChanges();
            }
            var statements = Statements();
            Db.Execute("DELETE FROM \"CmCustomer\"");
            return statements;
        }

        var cached = Run(null);
        var uncached = Run(0);
        Assert.Equal(uncached, cached);
        // The keyed statements carry the companies behind the key, as the boxed way sends them.
        Assert.All(cached.Where(s => s.StartsWith("UPDATE", StringComparison.Ordinal)), s => Assert.Contains("CompanyId", s, StringComparison.Ordinal));
    }

    [ConformanceFact]
    public void AnUpdateOfARowOfACompanyThatIsNotActiveChangesNoRow()
    {
        using var factory = Factory();
        Seed(factory);
        using var space = Open(factory, CompanyA, CompanyB);
        var row = space.GetObjectByKey<CmCustomer>(11)!;
        // The row moves to company C behind the ObjectSpace's back; the typed update then finds no row of an active company.
        Db.Execute($"UPDATE \"CmCustomer\" SET \"CompanyId\" = {Db.GuidLiteral(CompanyC)} WHERE \"Id\" = 11");
        row.Name = "changed";
        Assert.Equal(SpoObjectSpaceException.RowMissing, Assert.Throws<SpoObjectSpaceException>(space.CommitChanges).Code);
        Assert.Equal(2, CompanyRows(CompanyC));
    }
}
