using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Query;

public enum UfLevel
{
    Low,
    High,
}

[SpoEntity("0d6e3b51-7a2c-4f38-9c1e-5b7a2d9e4f01")]
public partial class UfCustomer : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("0d6e3b51-7a2c-4f38-9c1e-5b7a2d9e4f02")]
public partial class UfTask : SPOBaseObject
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
    [SpoField(3)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
    [SpoField(4)] public long? Size { get => field; set => SetPropertyValue(nameof(Size), ref field, value); }
    [SpoField(5)] public DateTime? Due { get => field; set => SetPropertyValue(nameof(Due), ref field, value); }
    [SpoField(6)] public Guid Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }
    [SpoField(7)] public Guid? Branch { get => field; set => SetPropertyValue(nameof(Branch), ref field, value); }
    [SpoField(8)] public UfLevel Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); }
    [SpoField(9)] public bool Active { get => field; set => SetPropertyValue(nameof(Active), ref field, value); }
    [SpoField(10)] public byte[]? Data { get => field; set => SetPropertyValue(nameof(Data), ref field, value); }
    [SpoField(11), SpoAssociation("UfTask-Customer")] public partial UfCustomer? Customer { get; set; }

    public string Display => Title + "!";
}

/// <summary>The criteria model (card P1.F10.6a): the tree each lambda builds, equality, the refusals at build time and the diagnostic text.</summary>
public sealed class SpoFilterTests
{
    private static readonly Guid Key = new("0199c000-0000-7000-8000-000000000001");

    private static SpoFilter F(System.Linq.Expressions.Expression<Func<UfTask, bool>> lambda) => SpoFilter.FromLambda(lambda);

    private static SpoFilterNode Root(System.Linq.Expressions.Expression<Func<UfTask, bool>> lambda) => F(lambda).Root;

    [Fact]
    public void EachComparisonOperatorBuildsAComparisonNode()
    {
        Assert.Equal(new SpoFilterComparison("Rank", SpoComparisonOperator.Equal, new SpoFilterLiteral(3)), Root(x => x.Rank == 3));
        Assert.Equal(new SpoFilterComparison("Rank", SpoComparisonOperator.NotEqual, new SpoFilterLiteral(3)), Root(x => x.Rank != 3));
        Assert.Equal(new SpoFilterComparison("Rank", SpoComparisonOperator.LessThan, new SpoFilterLiteral(3)), Root(x => x.Rank < 3));
        Assert.Equal(new SpoFilterComparison("Rank", SpoComparisonOperator.LessThanOrEqual, new SpoFilterLiteral(3)), Root(x => x.Rank <= 3));
        Assert.Equal(new SpoFilterComparison("Rank", SpoComparisonOperator.GreaterThan, new SpoFilterLiteral(3)), Root(x => x.Rank > 3));
        Assert.Equal(new SpoFilterComparison("Rank", SpoComparisonOperator.GreaterThanOrEqual, new SpoFilterLiteral(3)), Root(x => x.Rank >= 3));
        // A constant on the left turns the operator round.
        Assert.Equal(new SpoFilterComparison("Rank", SpoComparisonOperator.GreaterThan, new SpoFilterLiteral(3)), Root(x => 3 < x.Rank));
        Assert.Equal(new SpoFilterComparison("Active", SpoComparisonOperator.Equal, new SpoFilterLiteral(true)), Root(x => x.Active));
        // C# compares an enum as its underlying integer, so the value is that integer.
        Assert.Equal(new SpoFilterComparison("Level", SpoComparisonOperator.Equal, new SpoFilterLiteral(1)), Root(x => x.Level == UfLevel.High));
    }

    [Fact]
    public void NullComparisonsBuildNullChecksAndAnOrderingWithNullIsFalse()
    {
        string? none = null;
        Assert.Equal(new SpoFilterNullCheck("Note", true), Root(x => x.Note == null));
        Assert.Equal(new SpoFilterNullCheck("Note", false), Root(x => x.Note != none));
        Assert.Equal(new SpoFilterNullCheck("Size", false), Root(x => x.Size.HasValue));
        Assert.Equal(new SpoFilterNullCheck("Customer", true), Root(x => x.Customer == null));
        long? missing = null;
        Assert.Equal(SpoFilterConstant.FalseNode, Root(x => x.Size > missing));
    }

    [Fact]
    public void ReferencesCompareByTheirStoredKey()
    {
        Assert.Equal(new SpoFilterComparison("Customer", SpoComparisonOperator.Equal, new SpoFilterLiteral(Key)), Root(x => x.Customer!.Id == Key));
        Assert.Equal(new SpoFilterComparison("Customer", SpoComparisonOperator.NotEqual, new SpoFilterLiteral(Key)), Root(x => Key != x.Customer!.Id));
    }

    [Fact]
    public void StringMatchesBuildOrdinalMatchNodes()
    {
        Assert.Equal(new SpoFilterStringMatch("Title", SpoStringMatchKind.StartsWith, new SpoFilterLiteral("a")),
            Root(x => x.Title.StartsWith("a", StringComparison.Ordinal)));
        Assert.Equal(new SpoFilterStringMatch("Title", SpoStringMatchKind.EndsWith, new SpoFilterLiteral("a")),
            Root(x => x.Title.EndsWith("a", StringComparison.Ordinal)));
        Assert.Equal(new SpoFilterStringMatch("Title", SpoStringMatchKind.Contains, new SpoFilterLiteral("a")), Root(x => x.Title.Contains("a")));
    }

    [Fact]
    public void CombinatorsAndConstantsBuildTheirNodes()
    {
        var rank = new SpoFilterComparison("Rank", SpoComparisonOperator.Equal, new SpoFilterLiteral(1));
        var active = new SpoFilterComparison("Active", SpoComparisonOperator.Equal, new SpoFilterLiteral(true));
        Assert.Equal(new SpoFilterAnd(rank, active), Root(x => x.Rank == 1 && x.Active));
        Assert.Equal(new SpoFilterOr(rank, active), Root(x => x.Rank == 1 || x.Active));
        Assert.Equal(new SpoFilterNot(active), Root(x => !x.Active));
        var flag = true;
        Assert.Equal(new SpoFilterOr(SpoFilterConstant.TrueNode, rank), Root(x => flag || x.Rank == 1));

        var left = F(x => x.Rank == 1);
        var right = F(x => x.Active);
        Assert.Equal(new SpoFilterAnd(rank, active), left.And(right).Root);
        Assert.Equal(new SpoFilterOr(rank, active), left.Or(right).Root);
        Assert.Equal(new SpoFilterNot(rank), left.Not().Root);
        Assert.Equal(typeof(UfTask), SpoFilter.True.And(left).EntityType);
        Assert.Null(SpoFilter.True.Or(SpoFilter.False).EntityType);
        Assert.Equal("*: (TRUE OR FALSE)", SpoFilter.True.Or(SpoFilter.False).ToString());
    }

    [Fact]
    public void SetMembershipBuildsACanonicalSetAndANullInTheSetIsANullCheck()
    {
        Guid[] keys = [Key, Guid.Empty, Key];
        var set = Assert.IsType<SpoFilterIn>(Root(x => keys.Contains(x.Code)));
        Assert.Equal(new SpoFilterLiteralSet([Guid.Empty, Key]), set.Set);
        List<string> names = ["b", "a"];
        Assert.Equal(new SpoFilterIn("Title", new SpoFilterLiteralSet(["a", "b"])), Root(x => names.Contains(x.Title)));
        Assert.Equal(new SpoFilterIn("Rank", new SpoFilterLiteralSet([1, 2])), Root(x => Enumerable.Contains(new[] { 2, 1 }, x.Rank)));
        List<Guid?> withNull = [Key, null];
        Assert.Equal(new SpoFilterOr(new SpoFilterIn("Branch", new SpoFilterLiteralSet([Key])), new SpoFilterNullCheck("Branch", true)),
            Root(x => withNull.Contains(x.Branch)));
    }

    [Fact]
    public void ContextMarkersBecomeNamedContextValues()
    {
        Assert.Equal(new SpoFilterComparison("CreatedBy", SpoComparisonOperator.Equal, new SpoFilterContextValue(SpoFilterContextKind.UserId, typeof(string))),
            Root(x => x.CreatedBy == SpoFilterContext.UserId));
        Assert.Equal(new SpoFilterComparison("Code", SpoComparisonOperator.Equal, new SpoFilterContextValue(SpoFilterContextKind.TenantId, typeof(Guid))),
            Root(x => x.Code == SpoFilterContext.TenantId));
        Assert.Equal(new SpoFilterComparison("Branch", SpoComparisonOperator.NotEqual, new SpoFilterContextValue(SpoFilterContextKind.CurrentCompanyId, typeof(Guid))),
            Root(x => x.Branch != SpoFilterContext.CurrentCompanyId));
        Assert.Equal(new SpoFilterIn("Code", new SpoFilterContextValue(SpoFilterContextKind.ActiveCompanyIds, typeof(Guid))),
            Root(x => SpoFilterContext.ActiveCompanyIds.Contains(x.Code)));
        Assert.Equal(new SpoFilterIn("Title", new SpoFilterContextValue(SpoFilterContextKind.Roles, typeof(string))),
            Root(x => SpoFilterContext.Roles.Contains(x.Title)));
        Assert.Equal(new SpoFilterContextContains(new SpoFilterContextValue(SpoFilterContextKind.Roles, typeof(string)), "Admin"),
            Root(x => SpoFilterContext.Roles.Contains("Admin")));
        Assert.Equal(new SpoFilterContextNullCheck(new SpoFilterContextValue(SpoFilterContextKind.UserId, typeof(string)), true),
            Root(x => SpoFilterContext.UserId == null));
        Assert.Equal(new SpoFilterComparison("Rank", SpoComparisonOperator.LessThanOrEqual, new SpoFilterContextValue(SpoFilterContextKind.Item, typeof(int), "limit")),
            Root(x => x.Rank <= SpoFilterContext.Item<int>("limit")));
        Assert.Equal(new SpoFilterStringMatch("Title", SpoStringMatchKind.StartsWith, new SpoFilterContextValue(SpoFilterContextKind.UserId, typeof(string))),
            Root(x => x.Title.StartsWith(SpoFilterContext.UserId!, StringComparison.Ordinal)));
    }

    [Fact]
    public void ContextMarkersHaveNoValueOutsideAFilter()
    {
        Assert.Throws<InvalidOperationException>(() => SpoFilterContext.UserId);
        Assert.Throws<InvalidOperationException>(() => SpoFilterContext.ActiveCompanyIds);
        Assert.Throws<InvalidOperationException>(() => SpoFilterContext.Item<int>("k"));
    }

    [Fact]
    public void ALocalTimeIsConvertedToUtcAndAnUnspecifiedOneIsRefused()
    {
        var local = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Local);
        var utc = local.ToUniversalTime();
        Assert.Equal(F(x => x.Due < utc), F(x => x.Due < local));
        var unspecified = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Unspecified);
        Assert.Equal("Due", Assert.Throws<SpoQueryNotSupportedException>(() => F(x => x.Due < unspecified)).Operator);
    }

    [Fact]
    public void FiltersBuiltFromTheSameLambdaAndValuesAreEqual()
    {
        static SpoFilter Build(int rank, string title) => SpoFilter.FromLambda<UfTask>(x => x.Rank > rank && (x.Title == title || x.Note == null));
        Assert.Equal(Build(3, "a"), Build(3, "a"));
        Assert.Equal(Build(3, "a").GetHashCode(), Build(3, "a").GetHashCode());
        Assert.NotEqual(Build(3, "a"), Build(4, "a"));
        Assert.NotEqual(Build(3, "a"), Build(3, "b"));
        Guid[] one = [Key, Guid.Empty];
        Guid[] two = [Guid.Empty, Key, Key];
        Assert.Equal(F(x => one.Contains(x.Code)), F(x => two.Contains(x.Code)));
        Assert.Equal(F(x => x.Rank == 1).And(F(x => x.Active)), F(x => x.Rank == 1 && x.Active));
        Assert.NotEqual(F(x => x.Rank == 1).And(F(x => x.Active)), F(x => x.Active).And(F(x => x.Rank == 1)));
        Assert.NotEqual(F(x => x.Rank <= SpoFilterContext.Item<int>("a")), F(x => x.Rank <= SpoFilterContext.Item<int>("b")));
        Assert.Equal(SpoFilter.True, SpoFilter.True);
        Assert.NotEqual(SpoFilter.True, SpoFilter.False);
    }

    [Theory]
    [InlineData("ToUpper")]
    [InlineData("Display")]
    [InlineData("column comparison")]
    [InlineData("StartsWith")]
    [InlineData("Code (Guid)")]
    [InlineData("Equals")]
    [InlineData("Length")]
    [InlineData("Count")]
    [InlineData("GreaterThan")]
    [InlineData("Equal")]
    [InlineData("SpoFilterContext")]
    public void AnythingOutsideTheSubsetFailsWhenTheFilterIsBuilt(string named)
    {
        var ex = Assert.Throws<SpoQueryNotSupportedException>(() => named switch
        {
            "ToUpper" => F(x => x.Title.ToUpper(System.Globalization.CultureInfo.InvariantCulture) == "A"),
            "Display" => F(x => x.Display == "a"), // not stored
            "column comparison" => F(x => x.Rank == x.Size),
            "StartsWith" => F(x => x.Title.StartsWith("a", StringComparison.OrdinalIgnoreCase)), // not ordinal
            "Code (Guid)" => F(x => x.Code > Key),
            "Equals" => F(x => x.Title.Equals("a")),
            "Length" => F(x => (x.Note ?? x.Title).Length == 1),
            "Count" => F(x => new[] { 1 }.Count(r => r == x.Rank) > 0),
            "GreaterThan" => F(x => x.Customer != null && x.Customer.Id != Key && x.Rank > checked(x.Title.Length + 1)),
            "Equal" => F(x => x.Title == (string?)SpoFilterContext.Item<object>("k")),
            _ => F(x => x.Title == SpoFilterContext.UserId + "x"),
        });
        Assert.Equal("SPO1013", ex.Code);
        Assert.Equal(named, ex.Operator);
    }

    [Fact]
    public void AFieldOfAReferencedObjectIsNamedWithItsPath()
    {
        // Card P1.F18.2: the renderer joins the path; the filter only names it.
        Assert.Equal(new SpoFilterComparison("Customer.Name", SpoComparisonOperator.Equal, new SpoFilterLiteral("a")), Root(x => x.Customer!.Name == "a"));
        Assert.Equal(["Customer.Name"], F(x => x.Customer!.Name == "a").Fields);
    }

    [Fact]
    public void EqualityOnBytesBuildsAComparisonOrANullCheckAndEqualContentIsAnEqualFilter()
    {
        byte[] hash = [1, 2, 3];
        byte[] same = [1, 2, 3];
        byte[]? none = null;
        Assert.Equal(new SpoFilterComparison("Data", SpoComparisonOperator.Equal, new SpoFilterLiteral(hash)), Root(x => x.Data == hash));
        Assert.Equal(new SpoFilterComparison("Data", SpoComparisonOperator.NotEqual, new SpoFilterLiteral(hash)), Root(x => hash != x.Data));
        Assert.Equal(new SpoFilterNullCheck("Data", true), Root(x => x.Data == null));
        Assert.Equal(new SpoFilterNullCheck("Data", false), Root(x => x.Data != none));
        Assert.Equal(F(x => x.Data == hash), F(x => x.Data == same)); // a byte array is a value by its content
        Assert.Equal(F(x => x.Data == hash).GetHashCode(), F(x => x.Data == same).GetHashCode());
        Assert.NotEqual(F(x => x.Data == hash), F(x => x.Data == new byte[] { 1, 2 }));
        Assert.NotEqual(F(x => x.Data == hash), F(x => x.Data != hash));
        Assert.Equal(F(x => x.Data == new byte[0]), F(x => x.Data == Array.Empty<byte>()));
        Assert.NotEqual(F(x => x.Data == new byte[0]), F(x => x.Data == null));
        // The value does not show in the diagnostic text.
        Assert.DoesNotContain("1", F(x => x.Data == hash).ToString());
    }

    [Fact]
    public void AFilterKeepsTheBytesItWasBuiltWith()
    {
        byte[] hash = [1, 2, 3];
        var filter = F(x => x.Data == hash);
        hash[0] = 9;
        Assert.Equal(new SpoFilterComparison("Data", SpoComparisonOperator.Equal, new SpoFilterLiteral(new byte[] { 1, 2, 3 })), filter.Root);
    }

    [Fact]
    public void SetsOfBytesAreStillTheTypedError()
    {
        var hashes = new[] { new byte[] { 1 } };
        var ex = Assert.Throws<SpoQueryNotSupportedException>(() => F(x => hashes.Contains(x.Data!)));
        Assert.Equal("SPO1013", ex.Code);
    }

    [Fact]
    public void AContextValueOfAnotherTypeThanTheFieldIsRefused()
    {
        Assert.Throws<SpoQueryNotSupportedException>(() => F(x => x.Rank == SpoFilterContext.Item<long>("k")));
        Assert.Throws<SpoQueryNotSupportedException>(() => F(x => x.Title == (string?)SpoFilterContext.Item<object>("k")));
        Assert.Throws<SpoQueryNotSupportedException>(() => F(x => SpoFilterContext.ActiveCompanyIds == null));
    }

    [Fact]
    public void FiltersOfUnrelatedClassesCannotBeCombined()
    {
        var customer = SpoFilter.FromLambda<UfCustomer>(x => x.Name == "a");
        Assert.Throws<ArgumentException>(() => F(x => x.Active).And(customer));
    }

    [Fact]
    public void TheDiagnosticTextShowsStructureAndNamesButNoValue()
    {
        const string secret = "secret-text";
        var number = 424242;
        var key = new Guid("0199c000-0000-7000-8000-00000000beef");
        Guid[] set = [key];
        var filter = F(x => (x.Title == secret || x.Rank > number) && !x.Note!.Contains(secret)
            && set.Contains(x.Code) && x.CreatedBy == SpoFilterContext.UserId && x.Rank < SpoFilterContext.Item<int>("secret-key")
            && SpoFilterContext.Roles.Contains("secret-role"));

        var text = filter.ToString();
        Assert.Equal("UfTask: ((((((Title == @value OR Rank > @value) AND NOT Note Contains @value) AND Code IN @values)"
            + " AND CreatedBy == @Context.UserId) AND Rank < @Context.Item<Int32>) AND @Context.Roles CONTAINS @value)", text);
        foreach (var value in new[] { secret, "424242", key.ToString(), "secret-key", "secret-role" })
            Assert.DoesNotContain(value, text, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, filter.Root.ToString(), StringComparison.Ordinal);
    }
}
