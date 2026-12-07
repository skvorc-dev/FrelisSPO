using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Schema;

/// <summary>The index model, its names, the rendering of a condition and the comparison with a catalog (P1.F8.2a); no database.</summary>
public sealed class SchemaIndexTests
{
    private static string Quote(string name) => "\"" + new SqlIdentifier(name, 63).Value + "\"";

    [Fact]
    public void AnIndexKeepsItsNameColumnsUniquenessAndCondition()
    {
        var condition = SchemaIndexCondition.Equal("gone", false);
        var index = new SchemaIndex("ux_t_a_b", ["a", "b"], isUnique: true, condition);

        Assert.Equal(("ux_t_a_b", true), (index.Name, index.IsUnique));
        Assert.Equal(["a", "b"], index.Columns);
        Assert.Same(condition, index.Condition);
        Assert.Null(new SchemaIndex("ix_t_a", ["a"]).Condition);
        Assert.False(new SchemaIndex("ix_t_a", ["a"]).IsUnique);
    }

    [Fact]
    public void AnIndexNeedsANameAndColumnsEachOnce()
    {
        Assert.ThrowsAny<ArgumentException>(() => new SchemaIndex(" ", ["a"]));
        Assert.Throws<ArgumentException>(() => new SchemaIndex("ix", []));
        Assert.ThrowsAny<ArgumentException>(() => new SchemaIndex("ix", ["a", ""]));
        Assert.Throws<ArgumentException>(() => new SchemaIndex("ix", ["a", "a"]));
    }

    [Fact]
    public void AConditionIsAListOfCheckedTermsAndAnIntIsALong()
    {
        var condition = SchemaIndexCondition.NotNull("n").And(SchemaIndexCondition.NotEqual("n", 0)).And(SchemaIndexCondition.Equal("gone", false));

        Assert.Equal(
            [
                new SchemaIndexTerm("n", SchemaIndexOperator.IsNotNull),
                new SchemaIndexTerm("n", SchemaIndexOperator.NotEqual, 0L),
                new SchemaIndexTerm("gone", SchemaIndexOperator.Equal, false),
            ],
            condition.Terms);
        Assert.Equal(SchemaIndexCondition.Equal("n", 5), new SchemaIndexCondition([new SchemaIndexTerm("n", SchemaIndexOperator.Equal, 5)]));
        Assert.IsType<long>(new SchemaIndexCondition([new SchemaIndexTerm("n", SchemaIndexOperator.Equal, 5)]).Terms[0].Value);
    }

    [Fact]
    public void AConditionRefusesWhatItCannotRender()
    {
        Assert.Throws<ArgumentException>(() => new SchemaIndexCondition([]));
        Assert.ThrowsAny<ArgumentException>(() => SchemaIndexCondition.NotNull(" "));
        // No text, no other constant type, no constant on IS NOT NULL, no comparison without one, no unknown operator.
        Assert.Throws<ArgumentException>(() => new SchemaIndexCondition([new SchemaIndexTerm("a", SchemaIndexOperator.Equal, "x' OR 1=1 --")]));
        Assert.Throws<ArgumentException>(() => new SchemaIndexCondition([new SchemaIndexTerm("a", SchemaIndexOperator.Equal, 1.5)]));
        Assert.Throws<ArgumentException>(() => new SchemaIndexCondition([new SchemaIndexTerm("a", SchemaIndexOperator.IsNotNull, 1L)]));
        Assert.Throws<ArgumentException>(() => new SchemaIndexCondition([new SchemaIndexTerm("a", SchemaIndexOperator.NotEqual)]));
        Assert.Throws<ArgumentException>(() => new SchemaIndexCondition([new SchemaIndexTerm("a", (SchemaIndexOperator)9, 1L)]));
    }

    [Fact]
    public void ConditionsWithTheSameTermsInTheSameOrderAreEqual()
    {
        var one = SchemaIndexCondition.NotNull("n").And(SchemaIndexCondition.Equal("gone", false));
        var same = SchemaIndexCondition.NotNull("n").And(SchemaIndexCondition.Equal("gone", false));
        var other = SchemaIndexCondition.Equal("gone", false).And(SchemaIndexCondition.NotNull("n"));

        Assert.Equal(one, same);
        Assert.Equal(one.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(one, other);
        Assert.NotEqual(one, SchemaIndexCondition.NotNull("n"));
        Assert.False(one.Equals(null));
    }

    // ---- names ----

    [Fact]
    public void AnIndexNameIsThePrefixTheTableAndTheColumns()
    {
        Assert.Equal("ix_Order_Customer", SchemaNames.Index("Order", ["Customer"], 63));
        Assert.Equal("ux_Order_Company_Year_Number", SchemaNames.Index("Order", ["Company", "Year", "Number"], 63, unique: true));
    }

    [Fact]
    public void ALongNameIsCutToTheLimitWithAHashAndIsTheSameOnEveryRun()
    {
        var table = new string('t', 50);
        var first = SchemaNames.Index(table, [new string('a', 40)], 63);
        var second = SchemaNames.Index(table, [new string('a', 39) + "b"], 63);

        Assert.Equal(63, first.Length);
        Assert.Equal(63, second.Length);
        Assert.NotEqual(first, second);
        Assert.Equal(first, SchemaNames.Index(table, [new string('a', 40)], 63));
        Assert.Matches("_[0-9a-f]{8}$", first);
        // The shortened name is an identifier like any other.
        Assert.Equal(first, new SqlIdentifier(first, 63).Value);
        // A unique index and a plain one on the same columns never share a name, shortened or not.
        Assert.NotEqual(first, SchemaNames.Index(table, [new string('a', 40)], 63, unique: true));
    }

    [Theory]
    [InlineData("ix_Order_Customer", "Order", "app_", "ix_app_Order_Customer")]
    [InlineData("ux_Order_Customer", "Order", "app_", "ux_app_Order_Customer")]
    [InlineData("ix_Order_Customer", "Order", null, "ix_Order_Customer")]
    [InlineData("ix_Order_Customer", "Order", "", "ix_Order_Customer")]
    [InlineData("by_customer", "Order", "app_", "by_customer")] // a name of its own is used as written
    [InlineData("ix_OrderLine_Customer", "Order", "app_", "ix_OrderLine_Customer")] // another table's name
    public void AConventionNameOfAMigrationFollowsItsTableUnderThePrefix(string name, string table, string? prefix, string expected) =>
        Assert.Equal(expected, SchemaNames.MigrationIndex(name, table, prefix, 63));

    [Fact]
    public void APrefixedMigrationNameIsShortenedLikeTheNameOfACreatedSchema()
    {
        var table = new string('t', 30);
        var name = SchemaNames.Index(table, [new string('c', 28)], 63); // 62 characters: fits without the prefix
        Assert.Equal(62, name.Length);

        Assert.Equal(SchemaNames.Index("app_" + table, [new string('c', 28)], 63), SchemaNames.MigrationIndex(name, table, "app_", 63));
    }

    // ---- condition as SQL ----

    [Fact]
    public void AConditionRendersItsTermsWithQuotedColumnsAndTheDialectsLiterals()
    {
        var condition = SchemaIndexCondition.NotNull("Number").And(SchemaIndexCondition.NotEqual("Number", 0)).And(SchemaIndexCondition.Equal("Gone", false))
            .And(SchemaIndexCondition.Equal("Kind", -3)).And(SchemaIndexCondition.Equal("Live", true));

        Assert.Equal("\"Number\" IS NOT NULL AND \"Number\" <> 0 AND \"Gone\" = false AND \"Kind\" = -3 AND \"Live\" = true",
            SchemaIndexCheck.Render(condition, Quote, "true", "false"));
        Assert.Equal("\"Number\" IS NOT NULL AND \"Number\" <> 0 AND \"Gone\" = 0 AND \"Kind\" = -3 AND \"Live\" = 1",
            SchemaIndexCheck.Render(condition, Quote, "1", "0"));
    }

    [Theory]
    [InlineData("Gone\" = 0 OR 1 = 1 --")]
    [InlineData("a b")]
    [InlineData("a;b")]
    [InlineData("a'b")]
    public void AConditionColumnThatIsNotAnIdentifierIsRefusedWhenItIsRendered(string column) =>
        Assert.ThrowsAny<ArgumentException>(() => SchemaIndexCheck.Render(SchemaIndexCondition.Equal(column, false), Quote, "1", "0"));

    [Theory]
    // PostgreSQL prints parentheses and, for a wider column, a cast; SQL Server brackets and parentheses; SQLite the statement's text.
    [InlineData("(\"IsDeleted\" = false)", "\"IsDeleted\" = false")]
    [InlineData("((number IS NOT NULL) AND (number <> 0))", "\"number\" IS NOT NULL AND \"number\" <> 0")]
    [InlineData("((number IS NOT NULL) AND (number <> (0)::bigint))", "\"number\" IS NOT NULL AND \"number\" <> 0")]
    [InlineData("([Customer] IS NOT NULL AND [IsDeleted]=(0))", "[Customer] IS NOT NULL AND [IsDeleted] = 0")]
    [InlineData("([Number]<>(0))", "[Number] <> 0")]
    [InlineData("([Kind]=(-3))", "[Kind] = -3")]
    [InlineData("\"Gone\" = 0", "\"Gone\"   =   0")]
    public void TwoSpellingsOfOneConditionHaveTheSameNormalForm(string catalog, string rendered) =>
        Assert.Equal(SchemaIndexCheck.Normalize(catalog), SchemaIndexCheck.Normalize(rendered));

    [Fact]
    public void DifferentConditionsHaveDifferentNormalForms()
    {
        Assert.Equal("", SchemaIndexCheck.Normalize(null));
        Assert.Equal("", SchemaIndexCheck.Normalize(""));
        Assert.NotEqual(SchemaIndexCheck.Normalize("(a = 0)"), SchemaIndexCheck.Normalize("(a <> 0)"));
        Assert.NotEqual(SchemaIndexCheck.Normalize("(a = 0)"), SchemaIndexCheck.Normalize("(a = 1)"));
        Assert.NotEqual(SchemaIndexCheck.Normalize("(a IS NOT NULL)"), SchemaIndexCheck.Normalize("(a IS NULL)"));
        Assert.NotEqual(SchemaIndexCheck.Normalize("(a = 0)"), SchemaIndexCheck.Normalize("((a = 0) AND (b = 0))"));
    }

    // ---- comparison with a catalog ----

    private static readonly SchemaTable Table = new("T", [new SchemaColumn("a", SpoStorageType.Int32, false), new SchemaColumn("b", SpoStorageType.Int32, false),
        new SchemaColumn("gone", SpoStorageType.Boolean, false)], ["a"])
    {
        Indexes =
        [
            new SchemaIndex("ix_T_a_b", ["a", "b"]),
            new SchemaIndex("ux_T_b", ["b"], isUnique: true, SchemaIndexCondition.Equal("gone", false)),
        ],
    };

    private static List<SpoSchemaDifference> Compare(params ActualIndex[] actual)
    {
        var differences = new List<SpoSchemaDifference>();
        SchemaIndexCheck.Collect(Table, actual, index => index.Condition is null ? null : SchemaIndexCheck.Render(index.Condition, Quote, "true", "false"),
            StringComparer.Ordinal, differences);
        return differences;
    }

    private static readonly ActualIndex Plain = new("ix_T_a_b", ["a", "b"], false, null);
    private static readonly ActualIndex Unique = new("ux_T_b", ["b"], true, "(gone = false)");

    [Fact]
    public void MatchingIndexesAndExtraOnesAreNoDifference() =>
        Assert.Empty(Compare(Plain, Unique, new ActualIndex("ix_extra", ["b", "a"], true, "(a > 5)")));

    [Fact]
    public void EachDifferenceOfAnIndexIsReportedByItsNameInModelOrder()
    {
        Assert.Equal(
            [new SpoSchemaDifference(SpoSchemaMismatchKind.MissingIndex, "T") { Index = "ix_T_a_b" }, new SpoSchemaDifference(SpoSchemaMismatchKind.MissingIndex, "T") { Index = "ux_T_b" }],
            Compare());
        SpoSchemaDifference[] plainDiffers = [new SpoSchemaDifference(SpoSchemaMismatchKind.IndexDiffers, "T") { Index = "ix_T_a_b" }];
        SpoSchemaDifference[] uniqueDiffers = [new SpoSchemaDifference(SpoSchemaMismatchKind.IndexDiffers, "T") { Index = "ux_T_b" }];
        Assert.Equal(plainDiffers, Compare(Plain with { Columns = ["b", "a"] }, Unique));
        Assert.Equal(plainDiffers, Compare(Plain with { Columns = ["a"] }, Unique));
        Assert.Equal(plainDiffers, Compare(Plain with { IsUnique = true }, Unique));
        Assert.Equal(plainDiffers, Compare(Plain with { Condition = "(gone = false)" }, Unique));
        Assert.Equal(uniqueDiffers, Compare(Plain, Unique with { Condition = null }));
        Assert.Equal(uniqueDiffers, Compare(Plain, Unique with { Condition = "(gone = true)" }));
        Assert.Equal(uniqueDiffers, Compare(Plain, Unique with { IsUnique = false }));
    }

    [Fact]
    public void ADifferenceOfAnIndexReadsWithTheIndexAndTheTable()
    {
        var missing = new SpoSchemaMismatchException([new SpoSchemaDifference(SpoSchemaMismatchKind.MissingIndex, "T") { Index = "ux_T_b" }]);
        Assert.Equal(("ux_T_b", "T", null), (missing.Index, missing.Table, missing.Column));
        Assert.Contains("ux_T_b", missing.Message, StringComparison.Ordinal);
        Assert.Contains("'T'", missing.Message, StringComparison.Ordinal);

        var both = new SpoSchemaMismatchException(
        [
            new SpoSchemaDifference(SpoSchemaMismatchKind.IndexDiffers, "T") { Index = "ux_T_b" },
            new SpoSchemaDifference(SpoSchemaMismatchKind.MissingColumn, "T", "c"),
        ]);
        Assert.Contains("IndexDiffers T.ux_T_b", both.Message, StringComparison.Ordinal);
        Assert.Contains("MissingColumn T.c", both.Message, StringComparison.Ordinal);
    }
}
