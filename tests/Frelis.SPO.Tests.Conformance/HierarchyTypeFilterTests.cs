using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The root of the type-filter tests' hierarchy: a class of its own, with rows of its own in the table.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fb01")]
public partial class HtItem : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A middle class with two descendants: one in the root table, one with its own table.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fb02"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class HtBook : HtItem
{
    [SpoField(2)] public int Pages { get => field; set => SetPropertyValue(nameof(Pages), ref field, value); }
}

/// <summary>A leaf under the middle class, stored in the root table.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fb03"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HtNovel : HtBook
{
    [SpoField(3), SpoMaxLength(40)] public string Genre { get => field; set => SetPropertyValue(nameof(Genre), ref field, value); } = "";
}

/// <summary>A leaf under the middle class with its own table.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fb04"), SpoMapInheritance(SpoInheritance.OwnTable)]
public sealed partial class HtManual : HtBook
{
    [SpoField(4)] public int Edition { get => field; set => SetPropertyValue(nameof(Edition), ref field, value); }
}

/// <summary>A leaf beside the middle class, stored in the root table.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fb05"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HtTool : HtItem
{
    [SpoField(5)] public int Weight { get => field; set => SetPropertyValue(nameof(Weight), ref field, value); }
}

public sealed class HierarchyTypeFilterModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HtItem.SpoMetadata, HtBook.SpoMetadata, HtNovel.SpoMetadata, HtManual.SpoMetadata, HtTool.SpoMetadata];
}

/// <summary>
/// Filters by type over a hierarchy (card P1.F2b.7, D-84): <c>OfType&lt;T&gt;()</c> and <c>x is T</c> become the type condition of
/// <c>Query&lt;T&gt;()</c>; a type every row is collapses to no condition and a class outside the queried class's chain to no row; a member
/// of a narrower class is read only after <c>OfType&lt;T&gt;()</c>, and a type outside the hierarchy is the typed error.
/// </summary>
public abstract class HierarchyTypeFilterTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<HierarchyTypeFilterModule>().Build(NewProvider());

    private sealed record Seed(Guid Item, Guid Book, Guid Novel, Guid Manual, Guid Tool);

    private Seed Write(SpoModel model)
    {
        using var space = Open(model);
        var item = space.CreateObject<HtItem>();
        item.Name = "a-item";
        var book = space.CreateObject<HtBook>();
        (book.Name, book.Pages) = ("b-book", 80);
        var novel = space.CreateObject<HtNovel>();
        (novel.Name, novel.Pages, novel.Genre) = ("c-novel", 320, "crime");
        var manual = space.CreateObject<HtManual>();
        (manual.Name, manual.Pages, manual.Edition) = ("d-manual", 150, 2);
        var tool = space.CreateObject<HtTool>();
        (tool.Name, tool.Weight) = ("e-tool", 7);
        space.CommitChanges();
        return new Seed(item.Id, book.Id, novel.Id, manual.Id, tool.Id);
    }

    private static Guid[] Ids<T>(IEnumerable<T> objects) where T : HtItem => [.. objects.OrderBy(o => o.Name, StringComparer.Ordinal).Select(o => o.Id)];

    [ConformanceFact]
    public void OfTypeReturnsExactlyTheObjectsOfTheClassAndItsDescendants()
    {
        var model = Model();
        var seed = Write(model);
        using var space = Open(model);

        Assert.Equal([seed.Book, seed.Novel, seed.Manual], Ids(space.Query<HtItem>().OfType<HtBook>().ToList()));
        Assert.Equal([seed.Tool], Ids(space.Query<HtItem>().OfType<HtTool>().ToList()));
        Assert.Equal([seed.Manual], Ids(space.Query<HtItem>().OfType<HtManual>().ToList()));
        Assert.Equal([seed.Novel], Ids(space.Query<HtBook>().OfType<HtNovel>().ToList()));
        Assert.Equal(3, space.Query<HtItem>().OfType<HtBook>().Count());
        Assert.Equal(seed.Novel, space.Query<HtItem>().OfType<HtNovel>().Single().Id);
        // An ancestor of the queried class keeps its rows: OfType to it narrows nothing.
        Assert.Equal([seed.Book, seed.Novel, seed.Manual], Ids(space.Query<HtBook>().OfType<HtItem>().ToList()));
    }

    [ConformanceFact]
    public void IsInsideAFilterIsTheSameTypeConditionAndCombinesWithOtherConditions()
    {
        var model = Model();
        var seed = Write(model);
        using var space = Open(model);

        Assert.Equal([seed.Item, seed.Tool], Ids(space.Query<HtItem>().Where(x => x is HtTool || x.Name == "a-item").ToList()));
        Assert.Equal([seed.Book, seed.Manual], Ids(space.Query<HtItem>().Where(x => x is HtBook && !(x is HtNovel)).ToList()));
        Assert.Equal([seed.Novel], Ids(space.Query<HtItem>().Where(x => x is HtNovel).ToList()));
        Assert.Equal(1, space.Query<HtItem>().Count(x => x is HtManual));
        Assert.Equal(seed.Tool, space.FindObject<HtItem>(x => x is HtTool && x.Name == "e-tool")?.Id);
        Assert.Null(space.FindObject<HtItem>(x => x is HtBook && x.Name == "e-tool"));
    }

    [ConformanceFact]
    public void ATypeEveryRowIsAddsNoConditionAndAClassOutsideTheChainMatchesNoRow()
    {
        var model = Model();
        var seed = Write(model);
        using var space = Open(model);

        Assert.Equal(5, space.Query<HtItem>().Count(x => x is HtItem));
        Assert.Equal([seed.Book, seed.Novel, seed.Manual], Ids(space.Query<HtBook>().Where(x => x is HtItem).ToList()));
        Assert.Empty(space.Query<HtBook>().Where(x => ((HtItem)x) is HtTool).ToList());
        Assert.Equal(0, space.Query<HtBook>().Count(x => ((HtItem)x) is HtTool));
        Assert.Empty(space.Query<HtBook>().OfType<HtItem>().OfType<HtTool>().ToList());
        Assert.Equal([seed.Book, seed.Manual], Ids(space.Query<HtBook>().Where(x => !(((HtItem)x) is HtTool) && !(x is HtNovel)).ToList()));
    }

    [ConformanceFact]
    public void AfterOfTypeTheNarrowerClassesFieldsFilterSortAndProjectWhereverTheyAreStored()
    {
        var model = Model();
        var seed = Write(model);
        using var space = Open(model);

        Assert.Equal([seed.Novel, seed.Manual], Ids(space.Query<HtItem>().OfType<HtBook>().Where(b => b.Pages > 100).ToList()));
        Assert.Equal([80, 150, 320], space.Query<HtItem>().Where(x => x.Name != "zzz").OfType<HtBook>().OrderBy(b => b.Pages).Select(b => b.Pages).ToList());
        var manual = Assert.Single(space.Query<HtItem>().OfType<HtManual>().Where(m => m.Edition == 2 && m.Pages == 150).ToList());
        Assert.Equal((seed.Manual, "d-manual"), (manual.Id, manual.Name));
        Assert.Equal("crime", space.Query<HtItem>().OfType<HtNovel>().Select(n => n.Genre).Single());
        Assert.Equal(320, space.Query<HtItem>().OfType<HtBook>().Max(b => b.Pages));
        // A cast to a type every element already is reads the same column.
        Assert.Equal([seed.Tool], Ids(space.Query<HtItem>().OfType<HtTool>().Where(t => ((HtItem)t).Name == "e-tool").ToList()));
        Assert.Equal([seed.Novel, seed.Manual], Ids(space.Query<HtBook>().Cast<HtItem>().Where(x => x.Name != "b-book").ToList()));
        // Read-only and tracked queries return the same narrowed objects.
        Assert.Equal([seed.Book, seed.Novel, seed.Manual], Ids(space.Query<HtItem>().OfType<HtBook>().ReadOnly().ToList()));
    }

    [ConformanceFact]
    public void ACastToANarrowerClassWithoutOfTypeIsRefusedNamingTheMember()
    {
        using var space = Open(Model());

        var error = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<HtItem>().Where(x => ((HtBook)x).Pages > 1).ToList());
        Assert.Equal(SpoQueryNotSupportedException.ErrorCode, error.Code);
        Assert.Contains("Pages", error.Message, StringComparison.Ordinal);
        Assert.Contains("Weight", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<HtItem>().OrderBy(x => ((HtTool)x).Weight).ToList()).Message,
            StringComparison.Ordinal);
        Assert.Contains("Genre", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<HtBook>().Select(x => ((HtNovel)x).Genre).ToList()).Message,
            StringComparison.Ordinal);
        Assert.Contains("Edition", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<HtItem>().Where(x => (x as HtManual)!.Edition == 2).ToList()).Message,
            StringComparison.Ordinal);
        // Cast<T>() cannot fail a row in SQL as LINQ's cast would: only a type every element already is.
        Assert.Equal(SpoQueryNotSupportedException.ErrorCode, Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<HtItem>().Cast<HtTool>().ToList()).Code);
        // SQL would narrow before paging and LINQ after.
        Assert.Equal(SpoQueryNotSupportedException.ErrorCode, Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<HtItem>().Take(2).OfType<HtBook>().ToList()).Code);
    }

    [ConformanceFact]
    public void ATypeOutsideTheHierarchyIsTheTypedError()
    {
        using var space = Open(Model());

        var error = Assert.Throws<SpoObjectSpaceException>(() => space.Query<HtItem>().OfType<HlInvoice>().ToList());
        Assert.Equal(SpoObjectSpaceException.TypeNotInHierarchy, error.Code);
        Assert.Contains(nameof(HlInvoice), error.Message, StringComparison.Ordinal);
        Assert.Equal(SpoObjectSpaceException.TypeNotInHierarchy,
            Assert.Throws<SpoObjectSpaceException>(() => space.Query<HtItem>().Where(x => ((object)x) is HlInvoice).ToList()).Code);
        Assert.Equal(SpoObjectSpaceException.TypeNotInHierarchy,
            Assert.Throws<SpoObjectSpaceException>(() => space.Query<HtItem>().OfType<IDisposable>().Count()).Code);
    }
}
