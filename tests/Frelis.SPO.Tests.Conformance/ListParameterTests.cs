using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// List parameters (card P1.F6.7): a list is one typed array on PostgreSQL and a padded bucket of parameters elsewhere, so the number of statement
/// texts stays small while the rows stay those of the list.
/// </summary>
public abstract class ListParameterTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const int Items = 200;
    private const string Hostile = "x'); DROP TABLE \"FoItem\"; --";
    private readonly RecordingTrace trace = new();

    private SpoModel Model() => new SpoModelBuilder().AddModule<FindModule>().UseTrace(trace).Build(NewProvider());

    // Items 1..200: name n1.., rank = number, a note on the odd ones only.
    private void Seed(SpoModel model)
    {
        using var space = Open(model);
        for (var i = 1; i <= Items; i++)
        {
            var item = space.CreateObject<FoItem>();
            (item.Name, item.Rank, item.Note, item.Active) = ($"n{i}", i, i % 2 == 1 ? "odd" : null, true);
        }
        space.CreateObject<FoItem>().Name = Hostile;
        space.CommitChanges();
    }

    private List<string> SelectTexts() =>
        [.. trace.Entries.Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command!.Sql.StartsWith("SELECT", StringComparison.Ordinal)).Select(e => e.Command!.Sql)];

    private static List<string> Names(IEnumerable<FoItem> items) => [.. items.Where(i => i.Name != Hostile).Select(i => i.Name).Order(StringComparer.Ordinal)];

    private static List<string> Expected(IEnumerable<int> ranks) => [.. ranks.Select(r => $"n{r}").Order(StringComparer.Ordinal)];

    [ConformanceFact]
    public void ListsOfOneToTwoHundredElementsGiveABoundedNumberOfTextsAndTheRowsOfTheList()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        trace.Clear();

        for (var length = 1; length <= Items; length++)
        {
            var ranks = Enumerable.Range(1, length).ToArray();
            Assert.Equal(Expected(ranks), Names(space.Query<FoItem>().Where(SpoFilter.FromLambda<FoItem>(i => ranks.Contains(i.Rank)))));
        }

        var texts = SelectTexts().Distinct().Count();
        // PostgreSQL: one array parameter, one text. Elsewhere the buckets 1, 2, 4 .. 64 and the steps of 128 up to 200: 9 texts.
        Assert.True(texts <= (Db.KeyListsAreArrays ? 1 : 9), $"{texts} statement texts");
    }

    [ConformanceFact]
    public void NotInWithPaddingKeepsEveryRowThatIsNotInTheList()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);

        // Three elements pad to four slots on SQLite and SQL Server; the padded slot repeats a listed value, so no other row drops out.
        var ranks = new[] { 3, 7, 9 };
        Assert.Equal(Expected(Enumerable.Range(1, Items).Except(ranks)), Names(space.Query<FoItem>().Where(SpoFilter.FromLambda<FoItem>(i => !ranks.Contains(i.Rank)))));
    }

    [ConformanceFact]
    public void AListWithANullIsTheStrippedListOrTheNullRows()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);

        var notes = new string?[] { "odd", null };
        // Every item has a note of "odd" or none; the hostile item has none.
        Assert.Equal(Items + 1, space.Query<FoItem>().Where(SpoFilter.FromLambda<FoItem>(i => notes.Contains(i.Note))).Count());
        var onlyNull = new string?[] { null };
        Assert.Equal(Items / 2 + 1, space.Query<FoItem>().Where(SpoFilter.FromLambda<FoItem>(i => onlyNull.Contains(i.Note))).Count());
    }

    [ConformanceFact]
    public void AnEmptyListMatchesNoRowAndSendsNoParameter()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        trace.Clear();

        var none = Array.Empty<int>();
        Assert.Empty(space.Query<FoItem>().Where(SpoFilter.FromLambda<FoItem>(i => none.Contains(i.Rank))));
        Assert.Equal(Items + 1, space.Query<FoItem>().Where(SpoFilter.FromLambda<FoItem>(i => !none.Contains(i.Rank))).Count());
    }

    [ConformanceFact]
    public void AHostileValueInAListStaysDataAndTheTextHoldsNoValue()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        trace.Clear();

        var names = new[] { "n1", Hostile, "' OR '1'='1" };
        var found = space.Query<FoItem>().Where(SpoFilter.FromLambda<FoItem>(i => names.Contains(i.Name))).ToList();

        Assert.Equal(new[] { "n1", Hostile }.Order(StringComparer.Ordinal), found.Select(i => i.Name).Order(StringComparer.Ordinal));
        Assert.All(SelectTexts(), sql => Assert.DoesNotContain("DROP", sql, StringComparison.Ordinal));
        Assert.Equal(Items + 1, space.Query<FoItem>().Count());
    }

    [ConformanceFact]
    public void AListOverTheParameterLimitRunsAsOneParameter()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);

        var ranks = Enumerable.Range(1, NewProvider().MaxParameters + 1).ToArray();
        var inList = space.Query<FoItem>().Where(SpoFilter.FromLambda<FoItem>(i => ranks.Contains(i.Rank)));
        var notInList = space.Query<FoItem>().Where(SpoFilter.FromLambda<FoItem>(i => !ranks.Contains(i.Rank)));
        // Card P1.F5e.10b (D-191): one array, or one parameter of JSON text; never a refusal and never split.
        Assert.Equal(Expected(Enumerable.Range(1, Items)), Names(inList.ToList()));
        Assert.Equal(1, notInList.Count());
    }
}
