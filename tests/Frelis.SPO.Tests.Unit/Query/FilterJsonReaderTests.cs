using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Query;

/// <summary>
/// The JSON tree form of a filter (card P1.F18.5): the same tree as the text and the lambda, the closed operator list, the limits, and
/// context values only where the options allow them (D-164).
/// </summary>
public sealed class FilterJsonReaderTests
{
    private static readonly Guid Key = FilterParserTests.Key;
    private static readonly SpoFilterOptions WithContext = new() { AllowContextValues = true };

    private static SpoFilter L(Expression<Func<FpItem, bool>> lambda) => SpoFilter.FromLambda(lambda);

    // Single quotes keep the cases readable; no case needs a single quote inside a value.
    private static SpoFilter J(string json, SpoFilterOptions? options = null) => SpoFilter.FromJson<FpItem>(json.Replace('\'', '"'), options);

    private static SpoFilterSyntaxException Fails(string json, SpoFilterSyntaxError reason, SpoFilterOptions? options = null) =>
        FilterParserTests.Fails(() => J(json, options), reason);

    [Fact]
    public void ConditionsAndGroupsBuildTheTreeOfTheTextAndTheLambda()
    {
        Assert.Equal(L(x => x.Rank > 3), J("{'field':'Rank','op':'gt','value':3}"));
        Assert.Equal(L(x => x.Rank == 1 && x.Title != "a" && x.Note == null),
            J("{'logic':'and','filters':[{'field':'Rank','op':'eq','value':1},{'field':'Title','op':'ne','value':'a'},{'op':'eq','value':null,'field':'Note'}]}"));
        Assert.Equal(SpoFilter.Parse<FpItem>("Rank eq 1 and Title ne 'a' and Note eq null"),
            J("{'logic':'and','filters':[{'field':'Rank','op':'eq','value':1},{'field':'Title','op':'ne','value':'a'},{'field':'Note','op':'eq','value':null}]}"));
        Assert.Equal(L(x => x.Rank == 1 || !(x.Active && x.Rank == 2)),
            J("{'logic':'or','filters':[{'field':'Rank','op':'eq','value':1},{'logic':'not','filters':[{'logic':'and','filters':[{'field':'Active','op':'eq','value':true},{'field':'Rank','op':'eq','value':2}]}]}]}"));
        Assert.Equal(L(x => x.Rank == 1), J("{'logic':'and','filters':[{'field':'Rank','op':'eq','value':1}]}"));
    }

    [Fact]
    public void MatchesAndListsBuildTheTreeOfTheLambda()
    {
        List<Guid?> branches = [Key, null];
        Assert.Equal(L(x => x.Title.StartsWith("a", StringComparison.Ordinal)), J("{'field':'Title','op':'startswith','value':'a'}"));
        Assert.Equal(L(x => x.Title.EndsWith("a", StringComparison.Ordinal)), J("{'field':'Title','op':'endswith','value':'a'}"));
        Assert.Equal(L(x => x.Title.Contains("%_")), J("{'field':'Title','op':'contains','value':'%_'}"));
        int[] ranks = [3, 1];
        Assert.Equal(L(x => ranks.Contains(x.Rank)), J("{'field':'Rank','op':'in','value':[1,3]}"));
        Assert.Equal(L(x => branches.Contains(x.Branch)), J($"{{'field':'Branch','op':'in','value':['{Key}',null]}}"));
        Fails("{'field':'Rank','op':'in','value':1}", SpoFilterSyntaxError.InvalidLiteral);
        Fails("{'field':'Rank','op':'eq','value':[1]}", SpoFilterSyntaxError.InvalidLiteral);
        Fails("{'field':'Rank','op':'in','value':[[1]]}", SpoFilterSyntaxError.UnexpectedToken);
        Fails("{'field':'Title','op':'contains','value':5}", SpoFilterSyntaxError.InvalidLiteral);
        Fails("{'field':'Rank','op':'contains','value':'5'}", SpoFilterSyntaxError.OperatorNotAllowed);
    }

    [Fact]
    public void ValuesAreTypedByTheFieldInTheCanonicalForms()
    {
        Assert.Equal(L(x => x.Size == 9_223_372_036_854_775_807), J("{'field':'Size','op':'eq','value':'9223372036854775807'}"));
        Assert.Equal(L(x => x.Size == 5), J("{'field':'Size','op':'eq','value':5}"));
        Assert.Equal(L(x => x.Amount == 12.34m), J("{'field':'Amount','op':'eq','value':'12.34'}"));
        Assert.Equal(L(x => x.Amount == 12.34m), J("{'field':'Amount','op':'eq','value':12.34}"));
        Assert.Equal(L(x => x.Ratio < 2.5), J("{'field':'Ratio','op':'lt','value':2.5}"));
        Assert.Equal(L(x => x.Level == FpLevel.High), J("{'field':'Level','op':'eq','value':'High'}"));
        Assert.Equal(L(x => x.Code == Key), J($"{{'field':'Code','op':'eq','value':'{Key}'}}"));
        Assert.Equal(L(x => x.Customer!.Id == Key), J($"{{'field':'Customer.Id','op':'eq','value':'{Key}'}}"));
        Assert.Equal(L(x => x.Day == new DateOnly(2026, 11, 17)), J("{'field':'Day','op':'eq','value':'2026-11-17'}"));
        Assert.Equal(L(x => x.Active), J("{'field':'Active','op':'eq','value':true}"));
        byte[] bytes = [1, 2, 3];
        Assert.Equal(L(x => x.Data == bytes), J("{'field':'Data','op':'eq','value':'AQID'}"));
        Assert.Equal(L(x => x.Title == "a\"b\\cé"), SpoFilter.FromJson<FpItem>("{\"field\":\"Title\",\"op\":\"eq\",\"value\":\"a\\\"b\\\\c\\u00e9\"}"));

        Fails("{'field':'Rank','op':'eq','value':'3'}", SpoFilterSyntaxError.InvalidLiteral);
        long outsideRank = 2_147_483_648L;
        Assert.Equal(L(x => x.Rank == outsideRank), J("{'field':'Rank','op':'eq','value':2147483648}"));
        Assert.Equal(L(x => x.Rank == 1.5), J("{'field':'Rank','op':'eq','value':1.5}"));
        Fails("{'field':'Amount','op':'eq','value':'0.125'}", SpoFilterSyntaxError.LiteralOutOfRange);
        Fails("{'field':'Amount','op':'eq','value':'1,5'}", SpoFilterSyntaxError.InvalidLiteral);
        Fails("{'field':'Level','op':'eq','value':1}", SpoFilterSyntaxError.InvalidLiteral);
        Fails("{'field':'Active','op':'eq','value':'true'}", SpoFilterSyntaxError.InvalidLiteral);
        Fails("{'field':'Title','op':'eq','value':true}", SpoFilterSyntaxError.InvalidLiteral);
        Fails("{'field':'Due','op':'eq','value':'2026-11-17T12:00:00'}", SpoFilterSyntaxError.InvalidLiteral);
        Fails($"{{'field':'Code','op':'eq','value':'{Key:N}'}}", SpoFilterSyntaxError.InvalidLiteral);
        Fails("{'field':'Rank','op':'eq','value':{}}", SpoFilterSyntaxError.UnexpectedToken);
        Fails("{'field':'Size','op':'gt','value':null}", SpoFilterSyntaxError.OperatorNotAllowed);
    }

    [Fact]
    public void TheFormIsClosed()
    {
        Assert.Equal(SpoFilterTokenKind.JsonPropertyName, Fails("{'field':'Rank','op':'eq','value':1,'sql':'1=1'}", SpoFilterSyntaxError.UnknownMember).TokenKind);
        Fails("{'field':'Rank','op':'eq','value':1,'value':2}", SpoFilterSyntaxError.DuplicateMember);
        Fails("{'field':'Rank','op':'EQ','value':1}", SpoFilterSyntaxError.UnknownOperator);
        Fails("{'field':'Rank','op':'like','value':1}", SpoFilterSyntaxError.UnknownOperator);
        Fails("{'logic':'xor','filters':[{'field':'Rank','op':'eq','value':1}]}", SpoFilterSyntaxError.UnknownOperator);
        Fails("{'logic':'and','filters':[]}", SpoFilterSyntaxError.MissingMember);
        Fails("{'logic':'not','filters':[{'field':'Rank','op':'eq','value':1},{'field':'Rank','op':'eq','value':2}]}", SpoFilterSyntaxError.MissingMember);
        Fails("{'logic':'and','field':'Rank','filters':[{'field':'Rank','op':'eq','value':1}]}", SpoFilterSyntaxError.MissingMember);
        Fails("{'field':'Rank','op':'eq'}", SpoFilterSyntaxError.MissingMember);
        Fails("{'field':'Rank','value':1}", SpoFilterSyntaxError.MissingMember);
        Fails("{'op':'eq','value':1}", SpoFilterSyntaxError.MissingMember);
        Fails("{'field':'Rank','op':'eq','value':1,'key':'k'}", SpoFilterSyntaxError.MissingMember);
        Fails("{'field':'Rank','op':'eq','value':1,'filters':[]}", SpoFilterSyntaxError.MissingMember);
        Fails("{'field':5,'op':'eq','value':1}", SpoFilterSyntaxError.UnexpectedToken);
        Fails("[]", SpoFilterSyntaxError.UnexpectedToken);
        Fails("", SpoFilterSyntaxError.InvalidJson);
        Fails("{'field':'Rank','op':'eq','value':1} {}", SpoFilterSyntaxError.InvalidJson);
        Fails("{'field':'Rank','op':'eq','value':1,}", SpoFilterSyntaxError.InvalidJson);
        Fails("{'field':'Rank','op':'eq','value':1 /* x */}", SpoFilterSyntaxError.InvalidJson);
        Fails("{'field':'Rank','op':'eq','value':01}", SpoFilterSyntaxError.InvalidJson);
        Fails("{'field':'Rank'", SpoFilterSyntaxError.InvalidJson);
    }

    [Fact]
    public void NamesAreResolvedAndRefusedLikeInTheText()
    {
        var unknown = Fails("{'field':'Secret','op':'eq','value':1}", SpoFilterSyntaxError.UnknownName);
        Assert.Equal(10, unknown.Position);
        Assert.DoesNotContain("Secret", unknown.Message, StringComparison.Ordinal);
        Fails("{'field':'Name; DROP TABLE FpItem','op':'eq','value':1}", SpoFilterSyntaxError.UnknownName);
        Fails("{'field':'Children','op':'eq','value':null}", SpoFilterSyntaxError.CollectionPath);
        Fails("{'field':'Customer.Items','op':'eq','value':null}", SpoFilterSyntaxError.CollectionPath);
        Fails("{'field':'Display','op':'eq','value':'x'}", SpoFilterSyntaxError.NotFilterable);
        Fails("{'field':'rank','op':'eq','value':1}", SpoFilterSyntaxError.UnknownName);
    }

    [Fact]
    public void LimitsAreEnforcedWhileReading()
    {
        // Input size: checked before anything is read.
        var big = "{'field':'Title','op':'eq','value':'" + new string('a', 1000) + "'}";
        Assert.Equal(4096, Fails(big + new string(' ', 4097 - big.Length), SpoFilterSyntaxError.InputTooLong).Position);
        _ = J(big + new string(' ', 4096 - big.Length));

        // Depth 16 reads; the seventeenth group is refused where it starts, before the rest (here broken JSON) is read.
        static string Nest(int levels, string leaf) =>
            string.Concat(Enumerable.Repeat("{'logic':'not','filters':[", levels)) + leaf + string.Concat(Enumerable.Repeat("]}", levels));
        const string leaf = "{'field':'Rank','op':'eq','value':1}";
        _ = J(Nest(15, leaf));
        var tooDeep = Fails(Nest(16, leaf)[..^20] + "!!!", SpoFilterSyntaxError.TooDeep);
        Assert.Equal(16 * 26, tooDeep.Position);

        // Terms: the hundred-and-first condition is refused; what follows it is never read.
        var hundred = string.Join(",", Enumerable.Repeat(leaf, 100));
        _ = J("{'logic':'or','filters':[" + hundred + "]}");
        var many = Fails("{'logic':'or','filters':[" + hundred + "," + leaf + ",!!!", SpoFilterSyntaxError.TooManyTerms);
        Assert.Equal(25 + hundred.Length + 1, many.Position);

        // A literal: refused at its start, from the raw token.
        _ = J("{'field':'Title','op':'eq','value':'" + new string('a', 1024) + "'}");
        Assert.Equal(35, Fails("{'field':'Title','op':'eq','value':'" + new string('a', 1025) + "'!!!", SpoFilterSyntaxError.LiteralTooLong).Position);

        // A list: refused at the first value past the limit.
        var options = new SpoFilterOptions { MaxListItems = 2 };
        _ = J("{'field':'Rank','op':'in','value':[1,2]}", options);
        Assert.Equal(39, Fails("{'field':'Rank','op':'in','value':[1,2,3,!!!", SpoFilterSyntaxError.ListTooLong, options).Position);
    }

    [Fact]
    public void ContextValuesAreRefusedUnlessTheOptionsAllowThem()
    {
        var refused = Fails("{'field':'CreatedBy','op':'eq','context':'UserId'}", SpoFilterSyntaxError.ContextValueRefused);
        Assert.Equal(SpoFilterTokenKind.JsonPropertyName, refused.TokenKind);
        Fails("{'context':'Roles','op':'contains','value':'Admin'}", SpoFilterSyntaxError.ContextValueRefused);
        Fails("{'logic':'and','filters':[{'field':'Rank','op':'eq','value':1},{'field':'Code','op':'in','context':'ActiveCompanyIds'}]}", SpoFilterSyntaxError.ContextValueRefused);
    }

    [Fact]
    public void ContextValuesAreNamedNeverValued()
    {
        Assert.Equal(L(x => x.CreatedBy == SpoFilterContext.UserId), J("{'field':'CreatedBy','op':'eq','context':'UserId'}", WithContext));
        Assert.Equal(L(x => x.Code == SpoFilterContext.TenantId), J("{'field':'Code','op':'eq','context':'TenantId'}", WithContext));
        Assert.Equal(L(x => x.Branch != SpoFilterContext.CurrentCompanyId), J("{'field':'Branch','op':'ne','context':'CurrentCompanyId'}", WithContext));
        Assert.Equal(L(x => SpoFilterContext.ActiveCompanyIds.Contains(x.Code)), J("{'field':'Code','op':'in','context':'ActiveCompanyIds'}", WithContext));
        Assert.Equal(L(x => SpoFilterContext.Roles.Contains(x.Title)), J("{'field':'Title','op':'in','context':'Roles'}", WithContext));
        Assert.Equal(L(x => SpoFilterContext.Roles.Contains("Admin")), J("{'context':'Roles','op':'contains','value':'Admin'}", WithContext));
        Assert.Equal(L(x => SpoFilterContext.ActiveCompanyIds.Contains(Key)), J($"{{'context':'ActiveCompanyIds','op':'contains','value':'{Key}'}}", WithContext));
        Assert.Equal(L(x => SpoFilterContext.UserId == null), J("{'context':'UserId','op':'eq','value':null}", WithContext));
        Assert.Equal(L(x => SpoFilterContext.TenantId != null), J("{'context':'TenantId','op':'ne','value':null}", WithContext));
        Assert.Equal(L(x => x.Rank <= SpoFilterContext.Item<int>("limit")), J("{'field':'Rank','op':'le','context':'Item','key':'limit'}", WithContext));
        Assert.Equal(L(x => x.Title.StartsWith(SpoFilterContext.Item<string>("prefix")!, StringComparison.Ordinal)),
            J("{'field':'Title','op':'startswith','context':'Item','key':'prefix'}", WithContext));
        Assert.Equal(L(x => x.Note!.Contains(SpoFilterContext.UserId!)), J("{'field':'Note','op':'contains','context':'UserId'}", WithContext));

        Fails("{'field':'Rank','op':'eq','context':'UserId'}", SpoFilterSyntaxError.OperatorNotAllowed, WithContext);
        Fails("{'field':'Code','op':'gt','context':'TenantId'}", SpoFilterSyntaxError.OperatorNotAllowed, WithContext);
        Fails("{'field':'Code','op':'eq','context':'ActiveCompanyIds'}", SpoFilterSyntaxError.OperatorNotAllowed, WithContext);
        Fails("{'field':'Title','op':'in','context':'ActiveCompanyIds'}", SpoFilterSyntaxError.OperatorNotAllowed, WithContext);
        Fails("{'field':'Customer','op':'eq','context':'TenantId'}", SpoFilterSyntaxError.OperatorNotAllowed, WithContext);
        Fails("{'field':'CreatedBy','op':'eq','context':'Somebody'}", SpoFilterSyntaxError.InvalidLiteral, WithContext);
        Fails("{'field':'Rank','op':'eq','context':'Item'}", SpoFilterSyntaxError.MissingMember, WithContext);
        Fails("{'field':'Rank','op':'eq','context':'Item','key':''}", SpoFilterSyntaxError.MissingMember, WithContext);
        Fails("{'field':'CreatedBy','op':'eq','context':'UserId','key':'k'}", SpoFilterSyntaxError.MissingMember, WithContext);
        Fails("{'field':'CreatedBy','op':'eq','context':'UserId','value':'u'}", SpoFilterSyntaxError.MissingMember, WithContext);
        Fails("{'context':'UserId','op':'eq','value':'u'}", SpoFilterSyntaxError.OperatorNotAllowed, WithContext);
        Fails("{'context':'Item','key':'k','op':'eq','value':null}", SpoFilterSyntaxError.OperatorNotAllowed, WithContext);
        Fails("{'context':'Roles','op':'contains','value':5}", SpoFilterSyntaxError.OperatorNotAllowed, WithContext);
        Fails("{'context':'ActiveCompanyIds','op':'contains','value':'x'}", SpoFilterSyntaxError.InvalidLiteral, WithContext);
    }

    [Fact]
    public void AnEmptyListReadsAsTheLambdaWritesIt()
    {
        List<int> none = [];
        Assert.Equal(L(x => none.Contains(x.Rank)), J("{'field':'Rank','op':'in','value':[]}"));
        Assert.Equal(L(x => !none.Contains(x.Rank)), J("{'logic':'not','filters':[{'field':'Rank','op':'in','value':[]}]}"));
        Assert.Equal(L(x => none.Contains(x.Rank)), J("{'version':1,'filter':{'field':'Rank','op':'in','value':[]}}"));
        Guid?[] onlyNull = [null];
        Assert.Equal(L(x => onlyNull.Contains(x.Branch)), J("{'field':'Branch','op':'in','value':[null]}"));
        foreach (var filter in (SpoFilter[])[L(x => none.Contains(x.Rank)), L(x => !none.Contains(x.Rank)), L(x => onlyNull.Contains(x.Branch)),
            L(x => !onlyNull.Contains(x.Branch))])
            Assert.Equal(filter, SpoFilter.FromJson<FpItem>(filter.ToJson()));
    }

    [Theory]
    [InlineData("{'field':'Rank','op':'in','value':null}", SpoFilterSyntaxError.InvalidLiteral)]
    [InlineData("{'field':'Rank','op':'in','value':{}}", SpoFilterSyntaxError.UnexpectedToken)]
    [InlineData("{'field':'Rank','op':'in'}", SpoFilterSyntaxError.MissingMember)]
    [InlineData("{'field':'Rank','op':'eq','value':[]}", SpoFilterSyntaxError.InvalidLiteral)]
    [InlineData("{'field':'Title','op':'contains','value':[]}", SpoFilterSyntaxError.InvalidLiteral)]
    [InlineData("{'field':'Data','op':'in','value':[]}", SpoFilterSyntaxError.OperatorNotAllowed)]
    [InlineData("{'field':'Nope','op':'in','value':[]}", SpoFilterSyntaxError.UnknownName)]
    public void MalformedListsStayRefused(string json, SpoFilterSyntaxError reason) => Fails(json, reason);

    [Fact]
    public void TheTextFormStillRefusesAnEmptyList() =>
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.Parse<FpItem>("Rank in ()"));

    [Fact]
    public void AnEnumOfAnUnsignedBaseIsSavedByItsName()
    {
        JsonFlag[] flags = [JsonFlag.High, JsonFlag.Low];
        foreach (var filter in (SpoFilter[])[SpoFilter.FromLambda<JsonFlagRow>(x => x.Flag == JsonFlag.High),
            SpoFilter.FromLambda<JsonFlagRow>(x => flags.Contains(x.Flag))])
        {
            Assert.Contains("\"High\"", filter.ToJson(), StringComparison.Ordinal);
            Assert.Equal(filter, SpoFilter.FromJson<JsonFlagRow>(filter.ToJson()));
        }
        JsonFlag[] unnamed = [(JsonFlag)7];
        var other = SpoFilter.FromLambda<JsonFlagRow>(x => unnamed.Contains(x.Flag));
        Assert.Equal("Flag (JsonFlag)", Assert.Throws<SpoQueryNotSupportedException>(other.ToJson).Operator);
    }

    [Fact]
    public void TheNonGenericFormTakesTheEntityType()
    {
        Assert.Equal(L(x => x.Rank == 1), SpoFilter.FromJson(typeof(FpItem), "{\"field\":\"Rank\",\"op\":\"eq\",\"value\":1}", null));
        Assert.Throws<ArgumentException>(() => SpoFilter.FromJson(typeof(object), "{}", null));
    }

    [Theory]
    [InlineData("{'field':'Title','op':'eq','value':'x\\' OR 1=1 --'}")]
    [InlineData("{'field':'Title; DROP TABLE FpItem; --','op':'eq','value':'x'}")]
    [InlineData("{'field':'Title','op':'eq or 1=1','value':'x'}")]
    [InlineData("{'field':'Title','op':'eq','value':'x','where':'1=1'}")]
    [InlineData("{'field':'Title','op':'eq','value':'x' -- comment\n}")]
    public void InjectionAttemptsAreRefusedOrStayValues(string json)
    {
        try
        {
            var filter = J(json);
            Assert.Equal(L(x => x.Title == "x\" OR 1=1 --"), filter);
        }
        catch (SpoFilterSyntaxException ex)
        {
            foreach (var word in new[] { "DROP", "1=1", "comment", "where" })
                Assert.DoesNotContain(word, ex.Message, StringComparison.OrdinalIgnoreCase);
        }
    }
}

public enum JsonFlag : uint
{
    Low = 1,
    High = 3_000_000_000,
}

[SpoEntity("0199e3a0-5f11-7c2e-9d41-6b8a2f3c5b01")]
public partial class JsonFlagRow : SPOBaseObject
{
    [SpoField(1)] public JsonFlag Flag { get => field; set => SetPropertyValue(nameof(Flag), ref field, value); }
}
