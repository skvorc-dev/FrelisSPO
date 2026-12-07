using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Unit.ObjectSpace;

public sealed class SaveOrderTests
{
    private sealed record Row(string Name, params string[] Refers);

    private static (string Entity, SpoKeyValue Key) Id(string name) => ("T", new SpoKeyValue([name]));

    private static List<string> Sort(bool targetsFirst, params Row[] rows) =>
        SaveOrder.Sort(rows, r => Id(r.Name), r => r.Refers.Select(Id), targetsFirst).Select(r => r.Name).ToList();

    [Fact]
    public void RowsWithoutRelationsKeepTheirOrder()
    {
        Row[] input = [new("c"), new("a"), new("b")];
        Assert.Same(input, SaveOrder.Sort(input, r => Id(r.Name), r => r.Refers.Select(Id), targetsFirst: true, static r => r.Refers.Length > 0));
        Assert.Equal(["c", "a", "b"], Sort(true, new("c"), new("a"), new("b")));
        Assert.Equal(["c", "a", "b"], Sort(false, new("c"), new("a"), new("b")));
    }

    [Fact]
    public void AReferredRowComesBeforeTheRowsThatReferToItAndOthersStayPut()
    {
        // x waits for z, which was added last; y has no relation to either, so it is not held back.
        Assert.Equal(["y", "z", "x"], Sort(true, new("x", "z"), new("y"), new("z")));
    }

    [Fact]
    public void ADeleteOrderPutsTheReferringRowsFirst()
    {
        // z was queued before x, but x refers to z, so x is deleted first.
        Assert.Equal(["x", "z", "y"], Sort(false, new("z"), new("x", "z"), new("y")));
        Assert.Equal(["y", "x", "z"], Sort(false, new("y"), new("z"), new("x", "z")));
    }

    [Fact]
    public void AChainIsOrderedAcrossSeveralLevels()
    {
        Assert.Equal(["a", "b", "c"], Sort(true, new("c", "b"), new("b", "a"), new("a")));
    }

    [Fact]
    public void AReferenceToARowOutsideTheListOrToItselfIsIgnored()
    {
        Assert.Equal(["a", "b"], Sort(true, new("a", "missing", "a"), new("b")));
    }

    [Fact]
    public void RowsInACycleKeepTheirOrderAfterTheRowsThatCouldBePlaced()
    {
        Assert.Equal(["free", "a", "b"], Sort(true, new("a", "b"), new("b", "a"), new("free")));
    }

    // An insert row: what it refers to, and which of those references cannot be null.
    private sealed record Insert(string Name, string[] Refers, params string[] Required);

    private static (List<string> Order, int FirstInCycle) SortInserts(params Insert[] rows)
    {
        var sorted = SaveOrder.SortInserts(rows, r => Id(r.Name), r => r.Refers.Select(Id), r => r.Required.Select(Id), null, out var first);
        return (sorted.Select(r => r.Name).ToList(), first);
    }

    [Fact]
    public void InsertsWithoutACycleAreOrderedAsBeforeAndNoRowIsInACycle()
    {
        var (order, first) = SortInserts(new("x", ["z"], "z"), new("y", []), new("z", []));

        Assert.Equal(["y", "z", "x"], order);
        Assert.Equal(3, first);
    }

    [Fact]
    public void TheRowsOfACycleComeLastOrderedByTheirRequiredReferences()
    {
        // a refers to b by an optional reference, b to a by a required one: b needs a first, whatever was added first.
        var (order, first) = SortInserts(new("b", ["a"], "a"), new("a", ["b"]), new("free", []));

        Assert.Equal(["free", "a", "b"], order);
        Assert.Equal(1, first);
    }

    [Fact]
    public void ARowThatWaitsForACycleIsOrderedWithIt()
    {
        // x requires a; a and b refer to each other optionally, so they keep their order, and x follows a.
        var (order, first) = SortInserts(new("x", ["a"], "a"), new("a", ["b"]), new("b", ["a"]));

        Assert.Equal(["a", "x", "b"], order);
        Assert.Equal(0, first);
    }

    private sealed record Typed(string Entity, string Name, params string[] Refers);

    private static List<string> SortTyped(params Typed[] rows) =>
        SaveOrder.SortInserts(rows, r => (r.Entity, new SpoKeyValue([r.Name])), r => r.Refers.Select(n => rows.First(x => x.Name == n)).Select(x => (x.Entity, new SpoKeyValue([x.Name]))),
            r => r.Refers.Select(n => rows.First(x => x.Name == n)).Select(x => (x.Entity, new SpoKeyValue([x.Name]))), null, out _).Select(r => r.Name).ToList();

    [Fact]
    public void NewRowsOfOneEntityAreWrittenTogetherWhenNothingForbidsIt()
    {
        // Card P1.F6.9: a commit sends runs of one entity in one statement, so unrelated rows of one entity move together.
        Assert.Equal(["a1", "a2", "b1", "b2"], SortTyped(new("A", "a1"), new("B", "b1"), new("A", "a2"), new("B", "b2")));
    }

    [Fact]
    public void ParentsAndChildrenCreatedInterleavedAreWrittenAsOneRunOfEachWithParentsFirst()
    {
        Assert.Equal(["p1", "p2", "p3", "c1", "c2", "c3"],
            SortTyped(new("P", "p1"), new("C", "c1", "p1"), new("P", "p2"), new("C", "c2", "p2"), new("P", "p3"), new("C", "c3", "p3")));
    }

    [Fact]
    public void AChildNeverComesBeforeItsParentEvenWhenItsEntityWasPlacedLast()
    {
        // c1 refers to p9, which was created last: the run of C waits, and the order stays valid.
        var order = SortTyped(new("C", "c1", "p9"), new("P", "p1"), new("C", "c2", "p1"), new("P", "p9"));
        Assert.True(order.IndexOf("p9") < order.IndexOf("c1"));
        Assert.True(order.IndexOf("p1") < order.IndexOf("c2"));
        Assert.Equal(4, order.Count);
    }
}

