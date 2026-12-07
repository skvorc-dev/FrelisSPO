using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Sql;

public sealed class KeyListRendererTests
{
    private static readonly SchemaTable Table = new("Orders",
        [new("Id", SpoStorageType.Guid, false), new("Line", SpoStorageType.Int32, false), new("Total", SpoStorageType.Int32, false)], ["Id", "Line"]);

    private static SpoQuery Query(SpoPredicate? where, string? alias = null, int? take = null) =>
        new(Table, where, [], null, take, ["Id"]) { Alias = alias };

    private static SpoKeyInPredicate Keys(string[] columns, params object[][] keys) => new(columns, keys);

    [Fact]
    public void ASingleColumnKeyListIsOneInPredicateWithParameters()
    {
        var statement = SqlRendererTests.RendererWith(100).Select(Query(Keys(["Id"], ["a"], ["b"])));
        Assert.Equal("SELECT \"Id\" FROM \"Orders\" WHERE ((\"Id\" = $1) OR (\"Id\" = $2))", statement.Text);
        Assert.Equal(["a", "b"], statement.Parameters);
    }

    [Fact]
    public void ACompositeKeyListWithoutRowValuesIsAnOrOfAnds()
    {
        var statement = SqlRendererTests.RendererWith(100).Select(Query(Keys(["Id", "Line"], ["a", 1], ["b", 2])));
        Assert.Contains("(\"Id\" = $1 AND \"Line\" = $2) OR (\"Id\" = $3 AND \"Line\" = $4)", statement.Text);
        Assert.Equal(["a", 1, "b", 2], statement.Parameters);
    }

    [Fact]
    public void AnEmptyKeyListIsFalseAndHasNoParameters()
    {
        var statement = SqlRendererTests.RendererWith(100).Select(Query(Keys(["Id"])));
        Assert.Contains("WHERE FALSE", statement.Text);
        Assert.Empty(statement.Parameters);
    }

    // ---- A dialect that sends a one-column key list as one array parameter (card P1.F5c.2) ----

    [Fact]
    public void AnArrayDialectSendsAOneColumnKeyListAsOneTypedArrayParameter()
    {
        var statement = SqlRendererTests.RendererWith(100, arrays: true).Select(Query(Keys(["Id"], ["a"], ["b"], ["c"])));
        Assert.Equal("SELECT \"Id\" FROM \"Orders\" WHERE (\"Id\" = ANY($1))", statement.Text);
        Assert.Equal(["a", "b", "c"], Assert.IsType<string[]>(Assert.Single(statement.Parameters)));
    }

    [Fact]
    public void TheArrayHasTheTypeOfTheStoredKeys()
    {
        var renderer = SqlRendererTests.RendererWith(100, arrays: true);
        var (g1, g2) = (Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal([g1, g2], Assert.IsType<Guid[]>(Assert.Single(renderer.Select(Query(Keys(["Id"], [g1], [g2]))).Parameters)));
        Assert.Equal([1, 2], Assert.IsType<int[]>(Assert.Single(renderer.Select(Query(Keys(["Line"], [1], [2]))).Parameters)));
        Assert.Equal([1L, 2L], Assert.IsType<long[]>(Assert.Single(renderer.Select(Query(Keys(["Total"], [1L], [2L]))).Parameters)));
    }

    [Fact]
    public void TheStatementTextOfAnArrayKeyListDoesNotDependOnTheNumberOfKeys()
    {
        var renderer = SqlRendererTests.RendererWith(100, arrays: true);
        var two = renderer.Select(Query(Keys(["Id"], ["a"], ["b"])));
        var many = renderer.Select(Query(Keys(["Id"], [.. Enumerable.Range(0, 2500).Select(i => new object[] { "k" + i })])));
        Assert.Equal(two.Text, many.Text);
        Assert.Equal(2500, Assert.IsType<string[]>(Assert.Single(many.Parameters)).Length);
    }

    [Fact]
    public void AnArrayKeyListIsNeverSplitIntoBatches()
    {
        var keys = Enumerable.Range(0, 50).Select(i => new object[] { "k" + i }).ToArray();
        var statements = SqlRendererTests.RendererWith(4, arrays: true).SelectBatches(Query(new SpoAndPredicate(Keys(["Id"], keys),
            new SpoComparisonPredicate("Total", SpoComparisonOperator.Equal, 1))));
        var statement = Assert.Single(statements);
        Assert.Equal(2, statement.Parameters.Count); // the array and the other value
    }

    [Fact]
    public void ACompositeKeyListStaysAListOnAnArrayDialect()
    {
        var statement = SqlRendererTests.RendererWith(100, arrays: true).Select(Query(Keys(["Id", "Line"], ["a", 1], ["b", 2])));
        Assert.Contains("(\"Id\" = $1 AND \"Line\" = $2) OR (\"Id\" = $3 AND \"Line\" = $4)", statement.Text);
        Assert.Equal(["a", 1, "b", 2], statement.Parameters);
    }

    [Fact]
    public void AnEmptyOrMixedArrayKeyListIsHandledBeforeAnyStatement()
    {
        var renderer = SqlRendererTests.RendererWith(100, arrays: true);
        Assert.Contains("WHERE FALSE", renderer.Select(Query(Keys(["Id"]))).Text);
        // Keys of one column are stored the same way; two kinds in one list are a caller's error, never sent.
        Assert.Throws<ArgumentException>(() => renderer.Select(Query(Keys(["Id"], ["a"], [1]))));
    }

    // ---- A dialect that pads key lists to buckets (card P1.F6.7) ----

    private static IReadOnlyList<object[]> Numbers(int count) => [.. Enumerable.Range(1, count).Select(i => new object[] { i })];

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(5, 8)]
    [InlineData(33, 64)]
    [InlineData(64, 64)]
    [InlineData(65, 128)]
    [InlineData(129, 256)]
    [InlineData(200, 256)]
    public void TheBucketsAre1To64ThenStepsOf128(int count, int slots) => Assert.Equal(slots, KeyListBuckets.Slots(count));

    [Theory]
    [InlineData(1, 1)]
    [InlineData(7, 4)]
    [InlineData(17, 16)]
    [InlineData(100, 64)]
    [InlineData(127, 64)]
    [InlineData(128, 128)]
    [InlineData(300, 256)]
    public void AFullBatchIsTheLargestBucketThatFits(int available, int keys) =>
        Assert.Equal(keys, KeyListBuckets.Fit(available));

    [Fact]
    public void ListsOfOneToTwoHundredKeysGiveNineTextsAndEachRepeatsTheLastKey()
    {
        var renderer = SqlRendererTests.RendererWith(1000, pads: true);
        var texts = new HashSet<string>();
        for (var count = 1; count <= 200; count++)
        {
            var statement = renderer.Select(Query(Keys(["Id"], [.. Numbers(count)])));
            texts.Add(statement.Text);
            var slots = KeyListBuckets.Slots(count);
            Assert.Equal(slots, statement.Parameters.Count);
            Assert.Equal(Enumerable.Range(1, count).Concat(Enumerable.Repeat(count, slots - count)).Cast<object>(), statement.Parameters);
        }
        Assert.Equal(9, texts.Count);
    }

    [Fact]
    public void ACompositeKeyListPadsWholeKeys()
    {
        var statement = SqlRendererTests.RendererWith(100, pads: true).Select(Query(Keys(["Id", "Line"], ["a", 1], ["b", 2], ["c", 3])));
        Assert.Equal(["a", 1, "b", 2, "c", 3, "c", 3], statement.Parameters);
    }

    [Fact]
    public void AnEmptyKeyListIsStillFalseWithPadding()
    {
        var statement = SqlRendererTests.RendererWith(100, pads: true).Select(Query(Keys(["Id"])));
        Assert.Contains("WHERE FALSE", statement.Text);
        Assert.Empty(statement.Parameters);
    }

    [Fact]
    public void PaddingUnderNotKeepsTheListedValuesOnly()
    {
        var statement = SqlRendererTests.RendererWith(100, pads: true).Select(Query(new SpoNotPredicate(Keys(["Id"], ["a"], ["b"], ["c"]))));
        Assert.Contains("NOT", statement.Text);
        Assert.Equal(["a", "b", "c", "c"], statement.Parameters);
    }

    [Fact]
    public void HostileKeyValuesStayParametersWhenPadded()
    {
        var statement = SqlRendererTests.RendererWith(100, pads: true).Select(Query(Keys(["Id"], ["x'; DROP TABLE Orders; --"], ["' OR '1'='1"], ["\""])));
        Assert.DoesNotContain("DROP", statement.Text);
        Assert.DoesNotContain("1'='1", statement.Text);
        Assert.Equal(4, statement.Parameters.Count);
    }

    [Fact]
    public void PaddingNeverTurnsAStatementThatFitsIntoAnError()
    {
        // 7 keys pad to 8, which with the 3 other parameters is 11 over a limit of 10; the 7 keys fit, so the statement is rendered without padding.
        var where = new SpoAndPredicate(Keys(["Id"], [.. Numbers(7)]), new SpoAndPredicate(
            new SpoComparisonPredicate("Total", SpoComparisonOperator.Equal, 1),
            new SpoAndPredicate(new SpoComparisonPredicate("Total", SpoComparisonOperator.Equal, 2), new SpoComparisonPredicate("Total", SpoComparisonOperator.Equal, 3))));
        var statement = SqlRendererTests.RendererWith(10, pads: true).Select(Query(where));
        Assert.Equal(10, statement.Parameters.Count);
    }

    [Fact]
    public void AListThatDoesNotFitEvenUnpaddedIsStillTheTypedError() =>
        Assert.Equal("parameters", Assert.Throws<SpoQueryNotSupportedException>(() =>
            SqlRendererTests.RendererWith(5, pads: true).Select(Query(new SpoNotPredicate(Keys(["Id"], [.. Numbers(6)]))))).Operator);

    [Fact]
    public void BatchesOfAPaddingDialectAreBucketsAndNoStatementIsOverTheLimit()
    {
        // 3 other parameters; 17 slots left, so full batches are 16 keys and the last one pads to its bucket.
        var where = new SpoAndPredicate(Keys(["Id"], [.. Numbers(40)]), new SpoAndPredicate(
            new SpoComparisonPredicate("Total", SpoComparisonOperator.Equal, 1),
            new SpoAndPredicate(new SpoComparisonPredicate("Total", SpoComparisonOperator.Equal, 2), new SpoComparisonPredicate("Total", SpoComparisonOperator.Equal, 3))));
        var statements = SqlRendererTests.RendererWith(20, pads: true).SelectBatches(Query(where));

        Assert.Equal([16, 16, 8], statements.Select(s => s.Parameters.Count - 3));
        Assert.All(statements, s => Assert.True(s.Parameters.Count <= 20));
        // The key list is rendered first, so the first parameters of every batch are keys; the batches together hold every key.
        Assert.Equal(Enumerable.Range(1, 40), statements.SelectMany(s => s.Parameters.Take(s.Parameters.Count - 3).Cast<int>()).Distinct().Order());
    }

    [Fact]
    public void AnAliasQualifiesEveryColumn()
    {
        var query = new SpoQuery(Table, new SpoAndPredicate(
                new SpoComparisonPredicate("Total", SpoComparisonOperator.Equal, 5), Keys(["Id"], ["a"])),
            [new SpoOrdering("Line", false)], null, null, ["Id"]) { Alias = "o" };
        var statement = SqlRendererTests.RendererWith(100).Select(query);
        Assert.Equal(
            "SELECT \"o\".\"Id\" FROM \"Orders\" AS \"o\" WHERE ((\"o\".\"Total\" IS NOT DISTINCT FROM $1) AND ((\"o\".\"Id\" = $2)))"
            + " ORDER BY \"o\".\"Line\" ASC NULLS FIRST",
            statement.Text);
    }

    [Fact]
    public void ACountOverAnAliasedQueryQualifiesOnlyTheInnerSelect()
    {
        var statement = SqlRendererTests.RendererWith(100).Count(Query(null, "o"));
        Assert.Equal("SELECT COUNT(*) FROM (SELECT 1 FROM \"Orders\" AS \"o\") AS t", statement.Text);
    }

    [Theory]
    [InlineData("o\"; DROP TABLE Orders; --")]
    [InlineData("o o")]
    [InlineData("")]
    public void AHostileAliasIsRejected(string alias) =>
        Assert.ThrowsAny<ArgumentException>(() => SqlRendererTests.RendererWith(100).Select(Query(null, alias)));

    [Theory]
    [InlineData("Id\" OR 1=1 --")]
    [InlineData("Nope")]
    public void AColumnThatIsNotInTheTableIsRejected(string column) =>
        Assert.Throws<ArgumentException>(() => SqlRendererTests.RendererWith(100).Select(Query(Keys([column], ["a"]))));

    [Theory]
    [InlineData("'; DROP TABLE Orders; --")]
    [InlineData("a' OR '1'='1")]
    [InlineData("a /* c */ ; -- x")]
    public void HostileKeyValuesStayParameters(string value)
    {
        var statement = SqlRendererTests.RendererWith(100).Select(Query(Keys(["Id"], [value])));
        Assert.DoesNotContain(value, statement.Text);
        Assert.Equal([value], statement.Parameters);
    }

    [Fact]
    public void AKeyOfTheWrongSizeOrWithNullIsRejected()
    {
        var renderer = SqlRendererTests.RendererWith(100);
        Assert.Throws<ArgumentException>(() => renderer.Select(Query(Keys(["Id", "Line"], ["a"]))));
        Assert.Throws<ArgumentException>(() => renderer.Select(Query(new SpoKeyInPredicate(["Id"], [new object[] { null! }]))));
        Assert.Throws<ArgumentException>(() => renderer.Select(Query(new SpoKeyInPredicate([], [new object[] { "a" }]))));
    }

    [Fact]
    public void ALongKeyListIsSplitSoEveryBatchFitsMaxParameters()
    {
        // Three parameters for the other predicate; 10 - 3 = 7 keys per batch for a single column.
        var keys = Enumerable.Range(0, 20).Select(i => new object[] { "k" + i }).ToArray();
        var where = new SpoAndPredicate(Keys(["Id"], keys), new SpoAndPredicate(
            new SpoComparisonPredicate("Total", SpoComparisonOperator.Equal, 1),
            new SpoAndPredicate(new SpoComparisonPredicate("Total", SpoComparisonOperator.Equal, 2), new SpoComparisonPredicate("Total", SpoComparisonOperator.Equal, 3))));
        var statements = SqlRendererTests.RendererWith(10).SelectBatches(Query(where));

        Assert.Equal([7, 7, 6], statements.Select(s => s.Parameters.Count(p => p is string)));
        Assert.All(statements, s => Assert.True(s.Parameters.Count <= 10));
        Assert.Equal(keys.Select(k => (string)k[0]).ToList(), statements.SelectMany(s => s.Parameters.OfType<string>()).ToList());
    }

    [Fact]
    public void ACompositeKeyBatchCountsEveryColumnParameter()
    {
        var keys = Enumerable.Range(0, 5).Select(i => new object[] { "k" + i, i }).ToArray();
        var statements = SqlRendererTests.RendererWith(4).SelectBatches(Query(Keys(["Id", "Line"], keys)));
        Assert.Equal(3, statements.Count);
        Assert.All(statements, s => Assert.True(s.Parameters.Count <= 4));
    }

    [Fact]
    public void AShortKeyListIsOneStatement() =>
        Assert.Single(SqlRendererTests.RendererWith(100).SelectBatches(Query(Keys(["Id"], ["a"], ["b"]))));

    [Fact]
    public void AQueryWithoutAKeyListIsOneStatement() =>
        Assert.Single(SqlRendererTests.RendererWith(100).SelectBatches(Query(null)));

    [Fact]
    public void BatchingRejectsTake()
    {
        var renderer = SqlRendererTests.RendererWith(4);
        var keys = Enumerable.Range(0, 9).Select(i => new object[] { "k" + i }).ToArray();
        Assert.Throws<ArgumentException>(() => renderer.SelectBatches(Query(Keys(["Id"], keys), take: 5)));
    }

    // Card P1.F10.7: a query filter's set condition beside the keys of a keyed load; the longer list is split, the other goes whole into every batch.
    [Fact]
    public void WithTwoKeyListsTheLongerIsSplitAndTheOtherRepeated()
    {
        var renderer = SqlRendererTests.RendererWith(6);
        var keys = Enumerable.Range(0, 9).Select(i => new object[] { "k" + i }).ToArray();
        var set = Keys(["Id"], ["s0"], ["s1"]);
        var batches = renderer.SelectBatches(Query(new SpoAndPredicate(set, Keys(["Id"], keys))));
        Assert.Equal(3, batches.Count);
        Assert.All(batches, b => Assert.True(b.Parameters.Count <= 6));
        Assert.All(batches, b => Assert.Equal(["s0", "s1"], b.Parameters.Take(2)));
        Assert.Equal(keys.Select(k => k[0]), batches.SelectMany(b => b.Parameters.Skip(2)));
    }

    [Fact]
    public void ABatchLimitSmallerThanOneKeyIsRejected() =>
        Assert.Throws<ArgumentException>(() => SqlRendererTests.RendererWith(1).SelectBatches(Query(Keys(["Id", "Line"], ["a", 1], ["b", 2]))));

    private static SpoQuery Joined(SpoPredicate? outer, SpoPredicate? inner) =>
        new(Table, outer, [new SpoOrdering("Id", false)], null, null, ["Id"])
        {
            Alias = "j0",
            Join = new SpoJoin(
                new SpoQuery(Table, inner, [new SpoOrdering("Id", false)], null, null, ["Total"]) { Alias = "j1" }, "Line", "Total"),
        };

    [Fact]
    public void AJoinIsOneInnerJoinWithEachFilterOnItsOwnAliasAndAllValuesAsParameters()
    {
        var statement = SqlRendererTests.RendererWith(100).Select(Joined(
            new SpoComparisonPredicate("Total", SpoComparisonOperator.Equal, "a' OR '1'='1"),
            new SpoNullCheckPredicate("Line", false)));
        Assert.Equal(
            "SELECT \"j0\".\"Id\", \"j1\".\"Total\" FROM \"Orders\" AS \"j0\" INNER JOIN \"Orders\" AS \"j1\" ON \"j0\".\"Line\" = \"j1\".\"Total\""
            + " WHERE (\"j0\".\"Total\" IS NOT DISTINCT FROM $1) AND (\"j1\".\"Line\" IS NOT NULL)"
            + " ORDER BY \"j0\".\"Id\" ASC NULLS FIRST, \"j1\".\"Id\" ASC NULLS FIRST",
            statement.Text);
        Assert.Equal(["a' OR '1'='1"], statement.Parameters);
        Assert.Equal(2, SqlRenderer.SelectedColumns(Joined(null, null)).Count);
    }

    [Theory]
    [InlineData(null, "j1")]
    [InlineData("j0", null)]
    [InlineData("j0", "j0")]
    public void AJoinNeedsTwoDifferentAliases(string? outer, string? inner)
    {
        var query = Joined(null, null);
        query = query with { Alias = outer, Join = query.Join! with { Inner = query.Join!.Inner with { Alias = inner } } };
        Assert.Throws<ArgumentException>(() => SqlRendererTests.RendererWith(100).Select(query));
    }

    [Theory]
    [InlineData("Nope", "Total")]
    [InlineData("Line", "Id\" OR 1=1 --")]
    public void AJoinColumnThatIsNotInItsTableIsRejected(string outer, string inner)
    {
        var query = Joined(null, null);
        query = query with { Join = query.Join! with { OuterColumn = outer, InnerColumn = inner } };
        Assert.Throws<ArgumentException>(() => SqlRendererTests.RendererWith(100).Select(query));
    }
}
