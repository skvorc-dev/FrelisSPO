using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Query;

/// <summary>
/// <see cref="SpoFilter"/> as the one criteria model (card P1.F18.5b): the three input forms give equal filters, the versioned JSON form
/// round-trips every node and literal type, a stored filter is checked again against the model, the shape key leaves values out, and
/// <see cref="SpoFilter.Fields"/> lists what a filter reads.
/// </summary>
public sealed class SpoFilterModelTests
{
    private static readonly Guid Key = FilterParserTests.Key;
    private static readonly Guid Other = FilterParserTests.Other;
    private static readonly DateTime Noon = new(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);
    private static readonly SpoFilterOptions WithContext = new() { AllowContextValues = true };

    private static SpoFilter L(Expression<Func<FpItem, bool>> lambda) => SpoFilter.FromLambda(lambda);

    private static SpoFilter J(string json, SpoFilterOptions? options = null) => SpoFilter.FromJson<FpItem>(json.Replace('\'', '"'), options);

    private static SpoFilter RoundTrip(SpoFilter filter, SpoFilterOptions? options = null) => SpoFilter.FromJson<FpItem>(filter.ToJson(), options);

    private static SpoStoredFilterException Stored(string json) =>
        Assert.Throws<SpoStoredFilterException>(() => J(json));

    [Fact]
    public void LambdaTextAndJsonOfOneFilterAreEqualObjects()
    {
        int[] ranks = [3, 1];
        var lambda = L(x => x.Rank > 3 && (x.Title.StartsWith("a", StringComparison.Ordinal) || x.Note == null) && ranks.Contains(x.Rank)
            && x.Customer!.Id == Key && x.Level == FpLevel.High);
        var text = SpoFilter.Parse<FpItem>($"Rank gt 3 and (Title startswith 'a' or Note eq null) and Rank in (1, 3) and Customer.Id eq '{Key}' and Level eq 'High'");
        var json = RoundTrip(text);
        Assert.Equal(lambda, text);
        Assert.Equal(lambda, json);
        Assert.Equal(lambda.GetHashCode(), json.GetHashCode());
        Assert.Equal(lambda.ShapeKey, json.ShapeKey);
    }

    [Fact]
    public void TheVersionedFormRoundTripsEveryLiteralType()
    {
        List<long?> sizes = [1, 9_007_199_254_740_993];
        List<Guid?> branches = [Key, null];
        byte[] bytes = [0, 1, 254];
        var stamp = new DateTimeOffset(2026, 11, 17, 12, 30, 15, 123, TimeSpan.FromHours(2)).AddTicks(4567);
        SpoFilter[] filters =
        [
            L(x => x.Title == "x' OR '1'='1" && x.Note != "a; DROP TABLE x; --"),
            L(x => x.Rank >= -7 && x.Rank < int.MaxValue),
            L(x => x.Size == 9_007_199_254_740_993 || x.Size == -42 || x.Size == long.MinValue),
            L(x => x.Amount == 12.50m || x.Amount < -0.01m),
            L(x => x.Ratio > 0.1 || x.Ratio <= 1e300 || x.Ratio == 5),
            L(x => x.Due < Noon.AddTicks(1234567)),
            L(x => x.Stamp == stamp),
            L(x => x.Day == new DateOnly(2026, 2, 28)),
            L(x => x.Time > new TimeOnly(23, 59, 59, 999).Add(TimeSpan.FromTicks(9))),
            L(x => x.Code == Key && x.Branch != Other),
            L(x => x.Level == FpLevel.High && x.Stage != FpLevel.Low && x.Wide == FpWide.Huge && x.Maybe == FpLevel.Low),
            L(x => x.Active && x.Active == false),
            L(x => x.Data == bytes),
            L(x => x.Customer == null || x.Customer!.Id == Key),
            L(x => x.Customer != null),
            L(x => sizes.Contains(x.Size) || branches.Contains(x.Branch)),
            L(x => x.Title.StartsWith("a", StringComparison.Ordinal) || x.Title.EndsWith("%", StringComparison.Ordinal) || x.Title.Contains("_[")),
            L(x => !(x.Active && x.Rank == 1) || !x.Active),
            L(x => x.Rank == 1 || x.Rank == 2 || x.Rank == 3 || (x.Rank == 4 && (x.Rank == 5 || x.Rank == 6))),
            L(x => true),
            L(x => false),
            SpoFilter.True.And(L(x => x.Rank == 1)).Or(SpoFilter.False),
            L(x => x.CreatedBy == "u" && x.Id == Key),
        ];
        foreach (var filter in filters)
        {
            var json = filter.ToJson();
            Assert.StartsWith("{\"version\":1,\"filter\":", json, StringComparison.Ordinal);
            Assert.Equal(filter, SpoFilter.FromJson<FpItem>(json));
        }
        // The canonical forms: a decimal and a long beyond 2^53 as strings, an enum by name, a reference by its key path.
        var written = L(x => x.Amount == 12.50m && x.Size == 9_007_199_254_740_993 && x.Level == FpLevel.High && x.Customer!.Id == Key).ToJson();
        Assert.Contains("\"value\":\"12.50\"", written, StringComparison.Ordinal);
        Assert.Contains("\"value\":\"9007199254740993\"", written, StringComparison.Ordinal);
        Assert.Contains("\"value\":\"High\"", written, StringComparison.Ordinal);
        Assert.Contains("\"field\":\"Customer.Id\"", written, StringComparison.Ordinal);
        Assert.Contains("\"constant\":false", SpoFilter.False.ToJson(), StringComparison.Ordinal);
    }

    [Fact]
    public void ContextValuesSurviveAsNamesNeverAsValues()
    {
        SpoFilter[] filters =
        [
            L(x => x.CreatedBy == SpoFilterContext.UserId),
            L(x => x.Code == SpoFilterContext.TenantId && x.Branch != SpoFilterContext.CurrentCompanyId),
            L(x => SpoFilterContext.ActiveCompanyIds.Contains(x.Code) || SpoFilterContext.Roles.Contains(x.Title)),
            L(x => SpoFilterContext.Roles.Contains("Admin") && SpoFilterContext.ActiveCompanyIds.Contains(Key)),
            L(x => SpoFilterContext.UserId == null || SpoFilterContext.TenantId != null),
            L(x => x.Rank <= SpoFilterContext.Item<int>("limit")),
            L(x => x.Title.StartsWith(SpoFilterContext.Item<string>("prefix")!, StringComparison.Ordinal)),
        ];
        foreach (var filter in filters)
            Assert.Equal(filter, RoundTrip(filter, WithContext));
        var json = L(x => x.CreatedBy == SpoFilterContext.UserId).ToJson();
        Assert.Equal("{\"version\":1,\"filter\":{\"field\":\"CreatedBy\",\"op\":\"eq\",\"context\":\"UserId\"}}", json);
        // Input from outside may not name the context: the default options refuse it in the versioned form too.
        Assert.Equal(SpoFilterSyntaxError.ContextValueRefused, Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.FromJson<FpItem>(json)).Reason);
        // The form has no type for an item's null check.
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => L(x => SpoFilterContext.Item<string>("k") == null).ToJson()).Code);
    }

    [Fact]
    public void ANewerVersionIsRefusedBeforeTheTreeIsRead()
    {
        var newer = Stored("{'version':2,'filter':{'field':'Rank','op':'eq','value':1}}");
        Assert.Equal("SPO1238", newer.Code);
        Assert.Equal(2, newer.Version);
        Assert.Null(newer.Field);
        // Whatever a newer form puts in the tree: it is never read.
        Assert.Equal(7, Stored("{'version':7,'filter':{'shape':'new','op':'near'}}").Version);

        Assert.Equal(SpoFilterSyntaxError.InvalidLiteral, Assert.Throws<SpoFilterSyntaxException>(() => J("{'version':0,'filter':{'field':'Rank','op':'eq','value':1}}")).Reason);
        Assert.Equal(SpoFilterSyntaxError.InvalidLiteral, Assert.Throws<SpoFilterSyntaxException>(() => J("{'version':'1','filter':{'field':'Rank','op':'eq','value':1}}")).Reason);
        Assert.Equal(SpoFilterSyntaxError.InvalidLiteral, Assert.Throws<SpoFilterSyntaxException>(() => J("{'version':1.5,'filter':{'field':'Rank','op':'eq','value':1}}")).Reason);
        Assert.Equal(SpoFilterSyntaxError.MissingMember, Assert.Throws<SpoFilterSyntaxException>(() => J("{'version':1}")).Reason);
        Assert.Equal(SpoFilterSyntaxError.UnknownMember, Assert.Throws<SpoFilterSyntaxException>(() => J("{'version':1,'filter':{'field':'Rank','op':'eq','value':1},'entity':'FpItem'}")).Reason);
        Assert.Equal(SpoFilterSyntaxError.DuplicateMember, Assert.Throws<SpoFilterSyntaxException>(() => J("{'version':1,'version':1,'filter':{'field':'Rank','op':'eq','value':1}}")).Reason);
        Assert.Equal(SpoFilterSyntaxError.DuplicateMember, Assert.Throws<SpoFilterSyntaxException>(() => J("{'version':1,'filter':{'constant':true},'filter':{'constant':true}}")).Reason);
        Assert.Equal(SpoFilterSyntaxError.UnexpectedToken, Assert.Throws<SpoFilterSyntaxException>(() => J("{'version':1,'filter':[]}")).Reason);
        // The version comes first: otherwise the root is a bare tree, which has no "filter" member.
        Assert.Equal(SpoFilterSyntaxError.UnknownMember, Assert.Throws<SpoFilterSyntaxException>(() => J("{'filter':{'field':'Rank','op':'eq','value':1},'version':1}")).Reason);
        Assert.Equal(L(x => true), J(SpoFilter.True.ToJson()));
    }

    [Fact]
    public void AStoredFilterNamingARemovedFieldIsTheTypedErrorWithTheFieldName()
    {
        var removed = Stored("{'version':1,'filter':{'logic':'and','filters':[{'field':'Rank','op':'eq','value':1},{'field':'Priority','op':'gt','value':2}]}}");
        Assert.Equal("SPO1238", removed.Code);
        Assert.Equal("Priority", removed.Field);
        Assert.Null(removed.Version);
        Assert.Contains("Priority", removed.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(FpItem), removed.Message, StringComparison.Ordinal);
        Assert.Equal("Gone", Assert.Throws<SpoStoredFilterException>(() => J("{'version':1,'filter':{'field':'Gone','op':'in','context':'Roles'}}", WithContext)).Field);

        // The bare tree is input from outside: SPO1230 with a position, never the name.
        var bare = Assert.Throws<SpoFilterSyntaxException>(() => J("{'field':'Priority','op':'gt','value':2}"));
        Assert.Equal(SpoFilterSyntaxError.UnknownName, bare.Reason);
        Assert.DoesNotContain("Priority", bare.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void HostileMemberPathsAreRefused()
    {
        foreach (var path in new[] { "Title; DROP TABLE FpItem", "Title-- OR 1=1", "Children", "Children.Title", "Display", "Customer.Nope", "Customer.Items", "Title.Length", "" })
        {
            var json = "{'version':1,'filter':{'field':'" + path + "','op':'eq','value':'x'}}";
            Assert.Equal(path, Stored(json).Field);
            Assert.Throws<SpoFilterSyntaxException>(() => J("{'field':'" + path + "','op':'eq','value':'x'}"));
        }
        // Values stay values: a hostile text round-trips as text, and the shape key does not carry it.
        var hostile = L(x => x.Title == "x'); DROP TABLE FpItem; --");
        Assert.Equal(hostile, RoundTrip(hostile));
        Assert.DoesNotContain("DROP", hostile.ShapeKey, StringComparison.Ordinal);
    }

    [Fact]
    public void TheShapeKeyLeavesValuesOutAndKeepsWhatChangesTheSql()
    {
        int[] two = [1, 2];
        int[] otherTwo = [7, 9];
        int[] three = [1, 2, 3];
        Assert.Equal(L(x => x.Rank > 3).ShapeKey, L(x => x.Rank > 4).ShapeKey);
        Assert.Equal(L(x => x.Title.Contains("a") && x.Code == Key).ShapeKey, L(x => x.Title.Contains("secret") && x.Code == Other).ShapeKey);
        Assert.Equal(L(x => two.Contains(x.Rank)).ShapeKey, L(x => otherTwo.Contains(x.Rank)).ShapeKey);
        Assert.Equal(L(x => x.Rank > 3).ShapeKey, SpoFilter.Parse<FpItem>("Rank gt ?", [9]).ShapeKey);
        Assert.Equal(L(x => x.Rank > 3).ShapeKey, J("{'field':'Rank','op':'gt','value':12}").ShapeKey);

        Assert.NotEqual(L(x => x.Note == "a").ShapeKey, L(x => x.Note == null).ShapeKey);
        Assert.NotEqual(L(x => x.Rank > 3).ShapeKey, L(x => x.Rank >= 3).ShapeKey);
        Assert.NotEqual(L(x => x.Title == "a").ShapeKey, L(x => x.Note == "a").ShapeKey);
        Assert.NotEqual(L(x => two.Contains(x.Rank)).ShapeKey, L(x => three.Contains(x.Rank)).ShapeKey);
        Assert.NotEqual(L(x => x.Title.StartsWith("a", StringComparison.Ordinal)).ShapeKey, L(x => x.Title.EndsWith("a", StringComparison.Ordinal)).ShapeKey);
        Assert.NotEqual(L(x => x.Rank > 3 && x.Active).ShapeKey, L(x => x.Rank > 3 || x.Active).ShapeKey);
        Assert.NotEqual(L(x => !(x.Rank > 3)).ShapeKey, L(x => x.Rank > 3).ShapeKey);
        Assert.NotEqual(L(x => x.CreatedBy == SpoFilterContext.UserId).ShapeKey, L(x => x.CreatedBy == "u").ShapeKey);
        Assert.DoesNotContain("secret", L(x => x.Title.Contains("secret")).ShapeKey, StringComparison.Ordinal);
        Assert.DoesNotContain("limit", L(x => x.Rank <= SpoFilterContext.Item<int>("limit")).ShapeKey, StringComparison.Ordinal);
    }

    [Fact]
    public void FieldsListWhatTheFilterReadsOnceInOrder()
    {
        var filter = L(x => x.Rank > 1 && (x.Title == "a" || x.Rank < 5) && x.Customer!.Id == Key && x.Note != null && SpoFilterContext.UserId != null);
        Assert.Equal(["Rank", "Title", "Customer", "Note"], filter.Fields);
        Assert.Same(filter.Fields, filter.Fields);
        Assert.Empty(SpoFilter.True.Fields);
        Assert.Equal(["Code"], L(x => SpoFilterContext.ActiveCompanyIds.Contains(x.Code)).Fields);
    }
}
