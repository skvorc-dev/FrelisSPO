using System.Text.Json;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance.Security;

/// <summary>
/// The injection suite against every dynamic input form of card P1.F18.5: a hostile value in a text literal, a <c>?</c> argument and a
/// JSON value stays data and finds only its own row; SQL around a value, a malicious sort name and LIKE wildcards are refused or matched
/// literally; no error message contains the input. The payloads are those of <see cref="ValueInjectionTests"/>.
/// </summary>
public abstract class DynamicFilterInjectionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    // Long enough for the 10 000-character payload of the shared list.
    private static readonly SpoFilterOptions Wide = new() { MaxInputLength = 40_000, MaxLiteralLength = 20_000 };

    private SpoModel Model() => new SpoModelBuilder().AddModule<ValueModule>().Build(NewProvider());

    private long Count() => Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"ValueRecord\""), System.Globalization.CultureInfo.InvariantCulture);

    private static List<string> Names(ISpoObjectSpace space, SpoModel model, SpoFilter filter)
    {
        var info = model.FindEntity(typeof(ValueRecord))!; // Safe: the module registers ValueRecord.
        var predicate = FilterRenderer.Render(filter, info, null, null, model.Provider.Name);
        return [.. new SpoQueryable<ValueRecord>((SpoObjectSpace)space, typeof(ValueRecord), predicate).AsEnumerable().Select(r => r.Name).Order(StringComparer.Ordinal)];
    }

    private void Seed(SpoModel model, params string[] names)
    {
        using var space = Open(model);
        var number = 0;
        foreach (var name in names)
        {
            var record = space.CreateObject<ValueRecord>();
            record.Name = name;
            record.Note = name;
            record.Number = ++number;
        }
        space.CommitChanges();
    }

    [ConformanceTheory]
    [MemberData(nameof(ValueInjectionTests.MatchingPayloads), MemberType = typeof(ValueInjectionTests))]
    public void AHostileValueFindsOnlyItsOwnRowInEveryInputForm(string payload)
    {
        var model = Model();
        Seed(model, payload, "plain", payload + "x");
        using var space = Open(model);

        var literal = SpoFilter.Parse(typeof(ValueRecord), "Name eq '" + payload.Replace("'", "''", StringComparison.Ordinal) + "'", Wide, null);
        var argument = SpoFilter.Parse<ValueRecord>("Name eq ?", [payload]);
        var json = SpoFilter.FromJson<ValueRecord>("{\"field\":\"Name\",\"op\":\"eq\",\"value\":" + JsonSerializer.Serialize(payload) + "}", Wide);
        Assert.Equal(argument, literal);
        Assert.Equal(argument, json);
        Assert.Equal([payload], Names(space, model, literal));
        Assert.Equal([payload], Names(space, model, argument));
        Assert.Equal([payload], Names(space, model, json));

        // In a match every character is literal, LIKE wildcards and escapes included.
        var contains = SpoFilter.Parse<ValueRecord>("Name contains ?", [payload]);
        if (MatchRefused(payload.Length))
            AssertMatchRefused(() => Names(space, model, contains));
        else
            Assert.Equal(new[] { payload, "plain", payload + "x" }.Where(n => n.Contains(payload, StringComparison.Ordinal)).Order(StringComparer.Ordinal),
                Names(space, model, contains));
        Assert.Equal(3, Count()); // a tautology found no other row, and the table is still there
    }

    [ConformanceFact]
    public void LikeWildcardsAndEscapesMatchLiterally()
    {
        var model = Model();
        Seed(model, "a%b", "axb", "a_b", "ayb", "a\\b", "a[b]", "ab");
        using var space = Open(model);
        Assert.Equal(["a%b"], Names(space, model, SpoFilter.Parse<ValueRecord>("Name contains '%'")));
        Assert.Equal(["a_b"], Names(space, model, SpoFilter.Parse<ValueRecord>("Name contains '_'")));
        Assert.Equal(["a\\b"], Names(space, model, SpoFilter.Parse<ValueRecord>("Name contains '\\'")));
        Assert.Equal(["a[b]"], Names(space, model, SpoFilter.FromJson<ValueRecord>("{\"field\":\"Name\",\"op\":\"startswith\",\"value\":\"a[\"}")));
        Assert.Equal(["a%b"], Names(space, model, SpoFilter.Parse<ValueRecord>("Name endswith '%b'")));
    }

    // SQL Server matches text through LIKE, whose pattern holds at most 8 000 bytes: up to 1 998 characters match there, a longer text is
    // refused with SPO1231 before any SQL is sent, in a dynamic filter and in a lambda alike. The other providers match any length.
    [ConformanceTheory]
    [InlineData(1998)]
    [InlineData(1999)]
    [InlineData(10_000)]
    public void ALongTextMatchesExactlyOrIsRefusedBeforeAnySql(int length)
    {
        var core = "%_[" + new string('x', length - 6) + "] \\";
        var names = new[] { core, "pre" + core, core + "post", core + " ", core[1..], "plain" };
        var model = Model();
        Seed(model, names);
        using var space = Open(model);
        foreach (var (op, match, lambda) in new (string, Func<string, bool>, System.Linq.Expressions.Expression<Func<ValueRecord, bool>>)[]
        {
            ("startswith", n => n.StartsWith(core, StringComparison.Ordinal), x => x.Name.StartsWith(core, StringComparison.Ordinal)),
            ("endswith", n => n.EndsWith(core, StringComparison.Ordinal), x => x.Name.EndsWith(core, StringComparison.Ordinal)),
            ("contains", n => n.Contains(core, StringComparison.Ordinal), x => x.Name.Contains(core, StringComparison.Ordinal)),
        })
        {
            var filter = SpoFilter.Parse<ValueRecord>("Name " + op + " ?", [core]);
            if (MatchRefused(length))
            {
                AssertMatchRefused(() => Names(space, model, filter));
                AssertMatchRefused(() => space.Query<ValueRecord>().Where(lambda).ToList());
                continue;
            }
            var expected = names.Where(match).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(expected, Names(space, model, filter));
            Assert.Equal(expected, space.Query<ValueRecord>().Where(lambda).AsEnumerable().Select(r => r.Name).Order(StringComparer.Ordinal).ToList());
        }
    }

    private bool MatchRefused(int length) => NewProvider().Name == "SQL Server" && length > 1998;

    private static void AssertMatchRefused(Action match)
    {
        var ex = Assert.Throws<SpoValueException>(match);
        Assert.Equal(SpoValueException.MatchTextTooLongCode, ex.Code);
        Assert.Contains("Name", ex.Message, StringComparison.Ordinal);
        Assert.Contains("1998", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("xxxx", ex.Message, StringComparison.Ordinal);
    }

    [ConformanceTheory]
    [InlineData("Name eq 'x' or 1 eq 1")]
    [InlineData("Name eq 'x' or Number eq Number")]
    [InlineData("Name eq 'x'; DROP TABLE \"ValueRecord\"")]
    [InlineData("Name eq 'x' -- comment")]
    [InlineData("Name eq 'x' /* comment */ or Number gt 0")]
    [InlineData("Name eq x' OR '1'='1")]
    [InlineData("Name eq 'x' union select Name from ValueRecord")]
    [InlineData("Name eq 'x' or exists(select 1)")]
    public void SqlAroundAValueIsATypedErrorAndNothingRuns(string text)
    {
        var model = Model();
        Seed(model, "plain");
        var ex = Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.Parse<ValueRecord>(text));
        Assert.DoesNotContain(text, ex.Message, StringComparison.Ordinal);
        foreach (var word in new[] { "DROP", "comment", "union", "select", "'1'" })
            Assert.DoesNotContain(word, ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, Count());
    }

    [ConformanceTheory]
    [InlineData("{\"field\":\"Name; DROP TABLE ValueRecord; --\",\"op\":\"eq\",\"value\":\"x\"}")]
    [InlineData("{\"field\":\"Name\",\"op\":\"eq or 1=1\",\"value\":\"x\"}")]
    [InlineData("{\"field\":\"Name\",\"op\":\"eq\",\"value\":\"x\",\"sql\":\"1=1\"}")]
    [InlineData("{\"field\":\"Name\",\"op\":\"eq\",\"value\":\"x\"} ; DROP TABLE ValueRecord")]
    [InlineData("{\"logic\":\"or 1=1\",\"filters\":[{\"field\":\"Name\",\"op\":\"eq\",\"value\":\"x\"}]}")]
    public void HostileJsonIsATypedError(string json)
    {
        var model = Model();
        Seed(model, "plain");
        var ex = Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.FromJson<ValueRecord>(json));
        Assert.DoesNotContain("DROP", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("1=1", ex.Message, StringComparison.Ordinal);
        Assert.Equal(1, Count());
    }

    [ConformanceTheory]
    [InlineData("Name; DROP TABLE \"ValueRecord\"")]
    [InlineData("Name desc; DELETE FROM ValueRecord")]
    [InlineData("(SELECT Name FROM ValueRecord)")]
    [InlineData("Name -- comment")]
    [InlineData("CASE WHEN 1=1 THEN Name END")]
    [InlineData("\"Name\"")]
    [InlineData("Name COLLATE nocase")]
    [InlineData("1")]
    public void AMaliciousSortNameIsATypedErrorAndNothingRuns(string sort)
    {
        var model = Model();
        Seed(model, "b", "a");
        using var space = Open(model);
        var ex = Assert.Throws<SpoFilterSyntaxException>(() => space.Query<ValueRecord>().OrderBy(sort).ToList());
        foreach (var word in new[] { "DROP", "DELETE", "SELECT", "comment", "COLLATE" })
            Assert.DoesNotContain(word, ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["a", "b"], space.Query<ValueRecord>().OrderBy("Name").ToList().Select(r => r.Name).ToList());
        Assert.Equal(2, Count());
    }
}
