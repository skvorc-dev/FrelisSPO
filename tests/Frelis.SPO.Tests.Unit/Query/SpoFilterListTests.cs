using System.Globalization;
using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Query;

/// <summary>Lists of every type a single comparison takes, in saved filters (#557): the values the tree holds, the forms and the refusals.</summary>
public sealed class SpoFilterListTests
{
    private static readonly DateTime Noon = new(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);

    private static SpoFilter L(Expression<Func<FpItem, bool>> lambda) => SpoFilter.FromLambda(lambda);

    private static object[] Values(SpoFilter filter) => [.. Assert.IsType<SpoFilterLiteralSet>(Assert.IsType<SpoFilterIn>(filter.Root).Set).Values];

    [Fact]
    public void AListHoldsTheValuesASingleComparisonHolds()
    {
        FpLevel[] levels = [FpLevel.High, FpLevel.Low, FpLevel.High];
        FpWide[] wide = [FpWide.Huge];
        Assert.Equal([0, 1], Values(L(x => levels.Contains(x.Level))));
        Assert.Equal([5_000_000_000L], Values(L(x => wide.Contains(x.Wide))));
        DateTime?[] moments = [Noon.ToLocalTime(), Noon];
        Assert.Equal([Noon], Values(L(x => moments.Contains(x.Due))));
        Assert.Equal(DateTimeKind.Utc, ((DateTime)Values(L(x => moments.Contains(x.Due)))[0]).Kind);
        decimal[] amounts = [2.50m, 2.5m];
        Assert.Single(Values(L(x => amounts.Contains(x.Amount))));
    }

    [Fact]
    public void ATimeOfUnknownZoneInAListIsRefused()
    {
        DateTime?[] moments = [new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified)];
        Assert.Equal("Due", Assert.Throws<SpoQueryNotSupportedException>(() => L(x => moments.Contains(x.Due))).Operator);
    }

    [Fact]
    public void TextAndJsonBuildTheTreeOfTheLambdaForEveryType()
    {
        bool[] flags = [true];
        decimal[] amounts = [1.5m, 2m];
        double[] ratios = [1.5];
        DateOnly[] days = [new DateOnly(2026, 1, 2)];
        TimeOnly[] times = [new TimeOnly(12, 30)];
        DateTime?[] moments = [Noon];
        DateTimeOffset[] stamps = [new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(2))];
        FpLevel[] levels = [FpLevel.High];
        FpLevel?[] maybe = [FpLevel.Low, null];
        (Expression<Func<FpItem, bool>> Lambda, string Text)[] cases =
        [
            (x => flags.Contains(x.Active), "Active in (true)"),
            (x => amounts.Contains(x.Amount), "Amount in (1.5, 2)"),
            (x => ratios.Contains(x.Ratio), "Ratio in (1.5)"),
            (x => days.Contains(x.Day), "Day in ('2026-01-02')"),
            (x => times.Contains(x.Time), "Time in ('12:30')"),
            (x => moments.Contains(x.Due), "Due in ('2026-11-17T12:00:00Z')"),
            (x => stamps.Contains(x.Stamp), "Stamp in ('2026-01-02T03:04:05+02:00')"),
            (x => levels.Contains(x.Level), "Level in ('High')"),
            (x => levels.Contains(x.Stage), "Stage in ('High')"),
            (x => maybe.Contains(x.Maybe), "Maybe in ('Low', null)"),
        ];
        foreach (var (lambda, text) in cases)
        {
            var filter = L(lambda);
            Assert.Equal(filter, SpoFilter.Parse<FpItem>(text));
            Assert.Equal(filter, SpoFilter.FromJson<FpItem>(filter.ToJson()));
        }
    }

    // The exact text the previous versions wrote for the lists they took; it must load unchanged.
    [Fact]
    public void AStoredListOfThePresentFormStillLoads()
    {
        var code = new Guid("0199c000-0000-7000-8000-000000000001");
        var stored = """{"version":1,"filter":{"logic":"and","filters":[{"field":"Rank","op":"in","value":[1,3]},{"field":"Title","op":"in","value":["a","b"]},{"field":"Size","op":"in","value":[5]},{"field":"Code","op":"in","value":["0199c000-0000-7000-8000-000000000001"]}]}}""";
        int[] ranks = [3, 1];
        string[] titles = ["b", "a"];
        long?[] sizes = [5];
        Guid[] codes = [code];
        var filter = L(x => ranks.Contains(x.Rank) && titles.Contains(x.Title) && sizes.Contains(x.Size) && codes.Contains(x.Code));
        Assert.Equal(stored, filter.ToJson());
        Assert.Equal(filter, SpoFilter.FromJson<FpItem>(stored));
    }

    public static TheoryData<string, string> Hostile
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var name in new[] { "Active", "Amount", "Ratio", "Day", "Time", "Due", "Stamp", "Level", "Stage", "Maybe" })
            foreach (var value in new[] { "1' OR '1'='1", "High'; DROP TABLE x; --", "2026-01-02 /* x */", "1;1", "1 --", "true OR 1=1" })
                data.Add(name, value);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Hostile))]
    public void AHostileElementOfATextOrJsonListIsNotAValueOfTheType(string member, string value)
    {
        var text = string.Create(CultureInfo.InvariantCulture, $"{member} in ('{value.Replace("'", "''", StringComparison.Ordinal)}')");
        FilterParserTests.Fails(() => SpoFilter.Parse<FpItem>(text), SpoFilterSyntaxError.InvalidLiteral);
        var json = System.Text.Json.JsonSerializer.Serialize(new { field = member, op = "in", value = new[] { value } });
        FilterParserTests.Fails(() => SpoFilter.FromJson<FpItem>(json), SpoFilterSyntaxError.InvalidLiteral);
    }

    [Fact]
    public void ListsOfATypeWithoutASavedFormAreRefusedWithTheirOwnMessage()
    {
        byte[][] hashes = [[1]];
        var refused = Assert.Throws<SpoQueryNotSupportedException>(() => L(x => hashes.Contains(x.Data!)));
        Assert.Equal("SPO1013", refused.Code);
        Assert.Contains("saved filter", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Data", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Where", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("OrderBy", refused.Message, StringComparison.Ordinal);
        var ordered = Assert.Throws<SpoQueryNotSupportedException>(() => L(x => x.Code > Guid.Empty));
        Assert.Contains("saved filter", ordered.Message, StringComparison.Ordinal);
        var method = Assert.Throws<SpoQueryNotSupportedException>(() => L(x => x.Title.Equals("a")));
        Assert.Equal("Equals", method.Operator);
        Assert.Contains("saved filter", method.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEnumValueWithoutANameHasNoJsonFormAndSaysSo()
    {
        FpLevel[] levels = [(FpLevel)7];
        var refused = Assert.Throws<SpoQueryNotSupportedException>(() => L(x => levels.Contains(x.Level)).ToJson());
        Assert.Equal("SPO1013", refused.Code);
        Assert.Contains("saved filter", refused.Message, StringComparison.Ordinal);
    }
}
