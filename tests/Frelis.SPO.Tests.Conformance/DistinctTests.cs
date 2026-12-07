using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Card P1.F18.11: <c>Distinct()</c> after a projection is <c>SELECT DISTINCT</c>; on entities it changes nothing.</summary>
public abstract class DistinctTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<CollectionConditionModule>().Build(NewProvider());

    // Lines with the amounts 10, 10, 20, 5, 5 and 7 (the last one soft-deleted).
    private void Seed(SpoModel model)
    {
        using var space = Open(model);
        int[] amounts = [10, 10, 20, 5, 5, 7];
        for (var i = 0; i < amounts.Length; i++)
            space.CreateObject<CqLine>(i + 1).Amount = amounts[i];
        space.CommitChanges();
        space.Delete(space.GetObjectByKey<CqLine>(6)!);
        space.CommitChanges();
    }

    [ConformanceFact]
    public void DistinctOnOneColumnAndOnADtoReturnsEachValueOnce()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var lines = space.Query<CqLine>();

        Assert.Equal([5, 10, 20], lines.OrderBy(l => l.Amount).Select(l => l.Amount).Distinct().ToList());
        Assert.Equal([5, 10, 20], lines.OrderBy(l => l.Amount).Select(l => new Row(l.Amount)).Distinct().ToList().Select(r => r.Amount));
        Assert.Equal(3, lines.Select(l => l.Amount).Distinct().Count());
        Assert.Equal(5, lines.Select(l => l.Amount).Count());
    }

    private sealed record Row(int Amount);

    [ConformanceFact]
    public void DistinctPagesAndTotalsCountDistinctRows()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var distinct = space.Query<CqLine>().OrderBy(l => l.Amount).Select(l => new Row(l.Amount)).Distinct();

        Assert.Equal([10], distinct.Skip(1).Take(1).ToList().Select(r => r.Amount));
        var page = distinct.ToPage(1, 2);
        Assert.Equal([5, 10], page.Items.Select(r => r.Amount));
        Assert.Equal(3, page.TotalCount);
    }

    [ConformanceFact]
    public void AnOrderKeyThatIsNotSelectedAndAPageWithoutAnOrderAreRefused()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var lines = space.Query<CqLine>();

        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => lines.OrderBy(l => l.Id).Select(l => l.Amount).Distinct().ToList()).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => lines.Select(l => l.Amount).Distinct().Take(1).ToList()).Code);
    }

    [ConformanceFact]
    public void DistinctOnEntitiesChangesNothing()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);

        Assert.Equal(5, space.Query<CqLine>().Distinct().Count());
        Assert.Equal(5, space.Query<CqLine>().Distinct().ToList().Count);
    }

    [ConformanceFact]
    public void DistinctShowsInTheSql()
    {
        var model = Model();
        using var space = Open(model);

        Assert.Contains("SELECT DISTINCT", space.Query<CqLine>().Select(l => new Row(l.Amount)).Distinct().ToSqlString().ToString(), StringComparison.Ordinal);
    }
}
