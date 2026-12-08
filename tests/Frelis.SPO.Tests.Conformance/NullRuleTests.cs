using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A row of nullable pairs for the null rule (card P1.F18.1): each pair is compared with a value and with each other.</summary>
[SpoEntity("42524379-7277-4bfd-87b6-f4d5f25a5355")]
public partial class NrRow : SPOLiteObject<int>
{
    [SpoField(1)] public int? A { get => field; set => SetPropertyValue(nameof(A), ref field, value); }
    [SpoField(2)] public int? B { get => field; set => SetPropertyValue(nameof(B), ref field, value); }
    [SpoField(3), SpoMaxLength(20)] public string? S { get => field; set => SetPropertyValue(nameof(S), ref field, value); }
    [SpoField(4), SpoMaxLength(20)] public string? T { get => field; set => SetPropertyValue(nameof(T), ref field, value); }
    [SpoField(5)] public Guid? G { get => field; set => SetPropertyValue(nameof(G), ref field, value); }
    [SpoField(6)] public Guid? H { get => field; set => SetPropertyValue(nameof(H), ref field, value); }
    [SpoField(7)] public int N { get => field; set => SetPropertyValue(nameof(N), ref field, value); }
    [SpoField(8)] public int M { get => field; set => SetPropertyValue(nameof(M), ref field, value); }
    [SpoField(9)] public long? L { get => field; set => SetPropertyValue(nameof(L), ref field, value); }
}

public sealed class NullRuleModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [NrRow.SpoMetadata];
}

/// <summary>One leaf kind of the null rule: the filter, and the answer C# gives for a row (the documented table).</summary>
public sealed record NullRuleLeaf(string Name, Expression<Func<NrRow, bool>> Lambda, Func<NrRow, bool> Expected, bool HasLinqForm = true)
{
    public SpoFilter Filter => SpoFilter.FromLambda(Lambda);

    private static readonly Guid One = new("0199e200-0000-7000-8000-000000000001");
    private static readonly Guid Two = new("0199e200-0000-7000-8000-000000000002");
    private static readonly List<int?> WithoutNull = [1, 3];
    private static readonly List<int?> WithNull = [1, null];

    /// <summary>Every leaf kind the renderer emits for a nullable column; NOT over each is checked by the suites.</summary>
    public static readonly NullRuleLeaf[] All =
    [
        new("value-equal", x => x.A == 1, r => r.A == 1),
        new("value-not-equal", x => x.A != 1, r => r.A != 1),
        new("value-less", x => x.A < 2, r => r.A < 2),
        new("value-less-equal", x => x.A <= 1, r => r.A <= 1),
        new("value-greater", x => x.A > 1, r => r.A > 1),
        new("value-greater-equal", x => x.A >= 2, r => r.A >= 2),
        new("null", x => x.A == null, r => r.A == null),
        new("not-null", x => x.A != null, r => r.A != null),
        new("column-equal", x => x.A == x.B, r => r.A == r.B),
        new("column-not-equal", x => x.A != x.B, r => r.A != r.B),
        new("column-less", x => x.A < x.B, r => r.A < r.B),
        new("column-less-equal", x => x.A <= x.B, r => r.A <= r.B),
        new("column-greater", x => x.A > x.B, r => r.A > r.B),
        new("column-greater-equal", x => x.A >= x.B, r => r.A >= r.B),
        new("column-not-null-left", x => x.N < x.B, r => r.N < r.B),
        new("column-not-null-both", x => x.N >= x.M, r => r.N >= r.M),
        new("column-text-equal", x => x.S == x.T, r => r.S == r.T),
        new("column-text-not-equal", x => x.S != x.T, r => r.S != r.T),
        new("column-guid-equal", x => x.G == x.H, r => r.G == r.H),
        new("column-guid-not-equal", x => x.G != x.H, r => r.G != r.H),
        new("starts-with", x => x.S!.StartsWith("a", StringComparison.Ordinal), r => r.S is { } s && s.StartsWith('a')),
        new("ends-with", x => x.S!.EndsWith("b", StringComparison.Ordinal), r => r.S is { } s && s.EndsWith('b')),
        new("contains", x => x.S!.Contains("a"), r => r.S is { } s && s.Contains('a')),
        new("in", x => WithoutNull.Contains(x.A), r => r.A is 1 or 3, HasLinqForm: false),
        new("in-with-null", x => WithNull.Contains(x.A), r => r.A is 1 or null, HasLinqForm: false),
        new("value-guid-not-equal", x => x.G != One, r => r.G != One),
        new("value-long-greater", x => x.L > 5, r => r.L > 5),
    ];

    /// <summary>The rows: every combination of null and value on each side, and equal and unequal values.</summary>
    public static IEnumerable<(int? A, int? B, string? S, string? T, Guid? G, Guid? H, int N, int M, long? L)> Rows()
    {
        int?[] numbers = [null, 1, 2];
        string?[] texts = [null, "a", "ab", "b"];
        Guid?[] guids = [null, One, Two];
        var i = 0;
        foreach (var a in numbers)
            foreach (var b in numbers)
            {
                var s = texts[i % texts.Length];
                var t = texts[(i / 2) % texts.Length];
                var g = guids[i % guids.Length];
                var h = guids[(i + i / 3) % guids.Length];
                yield return (a, b, s, t, g, h, i % 3, (i + 1) % 2, a is null ? null : a * 4L);
                i++;
            }
        // The text and Guid pairs also meet as (null, null) and as equal values.
        yield return (null, null, null, null, null, null, 0, 0, null);
        yield return (2, 2, "ab", "ab", Two, Two, 1, 1, 9);
    }
}

/// <summary>
/// The two-valued null rule on the database (card P1.F18.1, D-46): for every leaf kind, over rows that hold nulls on either side, the
/// rows SQL selects are the rows C# selects, NOT selects exactly the other rows (so nothing is UNKNOWN), and the in-memory evaluator
/// agrees with SQL for every row.
/// </summary>
public abstract class NullRuleTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<NullRuleModule>().Build(NewProvider());

    private List<NrRow> Seed(SpoModel model)
    {
        using var space = Open(model);
        var id = 1;
        foreach (var row in NullRuleLeaf.Rows())
        {
            var item = space.CreateObject<NrRow>(id++);
            (item.A, item.B, item.S, item.T, item.G, item.H, item.N, item.M, item.L) = row;
        }
        space.CommitChanges();
        return [.. space.Query<NrRow>().ToList()];
    }

    private static List<int> Ids(IQueryable<NrRow> query) => [.. query.ToList().Select(r => r.Id).Order()];

    [ConformanceFact]
    public void EveryLeafSelectsTheRowsOfTheTableAndNotSelectsTheRest()
    {
        var model = Model();
        var rows = Seed(model);
        using var space = Open(model);
        var all = rows.Select(r => r.Id).Order().ToList();
        foreach (var leaf in NullRuleLeaf.All)
        {
            var expected = rows.Where(leaf.Expected).Select(r => r.Id).Order().ToList();
            var complement = all.Except(expected).ToList();
            Assert.True(expected.Count > 0 && complement.Count > 0, leaf.Name); // the rows exercise both answers
            Assert.Equal(expected, Ids(space.Query<NrRow>().Where(leaf.Filter)));
            Assert.Equal(complement, Ids(space.Query<NrRow>().Where(leaf.Filter.Not())));
            if (!leaf.HasLinqForm)
                continue;
            var not = Expression.Lambda<Func<NrRow, bool>>(Expression.Not(leaf.Lambda.Body), leaf.Lambda.Parameters);
            Assert.Equal(expected, Ids(space.Query<NrRow>().Where(leaf.Lambda)));
            Assert.Equal(complement, Ids(space.Query<NrRow>().Where(not)));
        }
    }

    [ConformanceFact]
    public void NotContainsReturnsTheRowsWithANullText()
    {
        var model = Model();
        var rows = Seed(model);
        using var space = Open(model);
        var nullText = rows.Where(r => r.S is null).Select(r => r.Id).ToHashSet();
        var found = Ids(space.Query<NrRow>().Where(x => !x.S!.Contains("a")));
        Assert.Superset(nullText, found.ToHashSet());
        Assert.Equal(found, Ids(space.Query<NrRow>().Where(SpoFilter.Parse<NrRow>("not S contains 'a'"))));
    }

    [ConformanceFact]
    public void TheEvaluatorAgreesWithSqlForEveryLeafAndRow()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var info = model.FindEntity(typeof(NrRow))!; // Safe: the module registers NrRow.
        var tracked = space.Query<NrRow>().ToList();
        foreach (var leaf in NullRuleLeaf.All)
        {
            foreach (var filter in new[] { leaf.Filter, leaf.Filter.Not() })
            {
                var inSql = Ids(space.Query<NrRow>().Where(filter)).ToHashSet();
                var evaluator = FilterEvaluator.Create(filter, info);
                foreach (var row in tracked)
                    Assert.True(inSql.Contains(row.Id) == evaluator.Matches(row, null), $"{leaf.Name} {filter} row {row.Id}");
            }
        }
    }

    [ConformanceFact]
    public void ColumnComparisonsAreTheSameInEveryFilterForm()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var lambda = SpoFilter.FromLambda<NrRow>(x => x.A < x.B || x.S == x.T);
        var stored = SpoFilter.FromJson<NrRow>(lambda.ToJson());
        Assert.Equal(lambda, stored);
        Assert.Contains("\"column\":\"B\"", lambda.ToJson(), StringComparison.Ordinal);
        Assert.Equal(["A", "B", "S", "T"], lambda.Fields);
        Assert.Equal(Ids(space.Query<NrRow>().Where(x => x.A < x.B || x.S == x.T)), Ids(space.Query<NrRow>().Where(stored)));
    }

    [ConformanceFact]
    public void ColumnComparisonsOutsideTheRuleAreRefused()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        // Another stored type, an order of text or Guid: refused (SPO1013), in LINQ and when the filter is built.
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<NrRow>().Where(x => x.A == x.L).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<NrRow>().Where(x => string.CompareOrdinal(x.S, x.T) < 0).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => SpoFilter.FromLambda<NrRow>(x => x.A == x.L));
        Assert.Throws<Abstractions.Exceptions.SpoFilterSyntaxException>(() => SpoFilter.FromJson<NrRow>("{\"field\":\"G\",\"op\":\"lt\",\"column\":\"H\"}"));
        Assert.Throws<Abstractions.Exceptions.SpoFilterSyntaxException>(() => SpoFilter.FromJson<NrRow>("{\"field\":\"A\",\"op\":\"eq\",\"column\":\"S\"}"));
        Assert.Throws<Abstractions.Exceptions.SpoFilterSyntaxException>(() => SpoFilter.FromJson<NrRow>("{\"field\":\"A\",\"op\":\"eq\",\"column\":\"B\",\"value\":1}"));
    }
}
