using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public abstract class RegisteredChildAggregateTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    public static SpoModelBuilder Builder() => new SpoModelBuilder().AddModule<CollectionConditionModule>()
        .RegisterQueryFunction(new SpoQueryFunctionRegistration("SumAbove", typeof(long), [typeof(int), typeof(int)],
            Templates("COALESCE(SUM(CASE WHEN {0} >= {1} THEN CAST({0} AS bigint) ELSE 0 END), 0)"), SpoQueryFunctionKind.Aggregate))
        .RegisterQueryFunction(new SpoQueryFunctionRegistration("CountNamed", typeof(long), [typeof(string), typeof(string)],
            Templates("COALESCE(SUM(CASE WHEN {0} = {1} THEN CAST(1 AS bigint) ELSE 0 END), 0)"), SpoQueryFunctionKind.Aggregate));

    private static IReadOnlyDictionary<string, string> Templates(string expression) => new Dictionary<string, string>
    {
        ["SQLite"] = expression,
        ["PostgreSQL"] = expression,
        ["SQL Server"] = expression,
    };

    private void Seed(SpoModel model)
    {
        using var space = Open(model);
        var first = space.CreateObject<CqOrder>(1);
        var second = space.CreateObject<CqOrder>(2);
        var third = space.CreateObject<CqOrder>(3);
        var actual = space.CreateObject<CqLine>(1);
        (actual.Order, actual.Amount) = (first, 20);
        var low = space.CreateObject<CqLine>(2);
        (low.Order, low.Amount) = (first, 5);
        var hidden = space.CreateObject<CqLine>(3);
        (hidden.Order, hidden.Amount) = (first, -100);
        var removed = space.CreateObject<CqLine>(4);
        (removed.Order, removed.Amount) = (second, 80);
        var tag = space.CreateObject<CqTag>(1);
        tag.Label = "x' OR 1=1; --";
        first.Tags.Add(tag);
        third.Tags.Add(tag);
        space.CommitChanges();
        space.Delete(removed);
        space.CommitChanges();
    }

    [ConformanceFact]
    public void ChildAggregateUsesVisibleChildrenInFiltersProjectionsAndSorts()
    {
        var model = Builder().Build(NewProvider());
        Seed(model);
        using var space = Open(model);
        var query = space.Query<CqOrder>();
        var lower = 10;
        var matching = SpoFilter.FromLambda<CqOrder>(order => SpoQueryFunctions.Aggregate<long, CqLine>(
            order.Lines, "SumAbove", line => new object?[] { line.Amount, lower }) >= 20L);
        var parsed = SpoFilter.Parse<CqOrder>("Lines.aggregate(SumAbove, Amount, ?) ge 20", [lower]);
        Assert.Contains("Lines.Amount", parsed.Fields);
        Assert.Equal(matching, SpoFilter.FromJson<CqOrder>(matching.ToJson()));
        Assert.Equal(parsed, SpoFilter.FromJson<CqOrder>(parsed.ToJson()));
        foreach (var filter in new[] { matching, parsed, SpoFilter.FromJson<CqOrder>(parsed.ToJson()) })
            Assert.Equal(1, Assert.Single(query.Where(filter)).Id);
        Assert.Equal(1, Assert.Single(query.Where(order => 20L <= SpoQueryFunctions.Aggregate<long, CqLine>(
            order.Lines, "SumAbove", line => new object?[] { line.Amount, lower }))).Id);
        Assert.Throws<SpoQueryNotSupportedException>(() => parsed.ToPredicate<CqOrder>(model, space.Context));

        var ordered = query.OrderByDescending(order => SpoQueryFunctions.Aggregate<long, CqLine>(
                order.Lines, "SumAbove", line => new object?[] { line.Amount, lower }))
            .ThenBy(order => order.Id)
            .Select(order => new
            {
                order.Id,
                Total = SpoQueryFunctions.Aggregate<long, CqLine>(order.Lines, "SumAbove", line => new object?[] { line.Amount, lower }),
            }).ToArray();
        Assert.Equal([(1, 20L), (2, 0L), (3, 0L)], ordered.Select(row => (row.Id, row.Total)));

        var everyAmount = query.Where(order => SpoQueryFunctions.Aggregate<long, CqLine>(
            order.Lines, "SumAbove", line => new object?[] { line.Amount, -200 }) == 25L);
        Assert.Equal(1, Assert.Single(everyAmount).Id);
    }

    [ConformanceFact]
    public void ManyToManyAggregatesTreatSqlShapedOperandsAsValues()
    {
        var model = Builder().Build(NewProvider());
        Seed(model);
        using var space = Open(model);
        var filter = SpoFilter.Parse<CqOrder>("Tags.aggregate(CountNamed, Label, ?) eq 1", ["x' OR 1=1; --"]);
        var result = space.Query<CqOrder>().Where(filter).OrderBy(order => order.Id).Select(order => order.Id).ToArray();
        Assert.Equal([1, 3], result);
    }

    [ConformanceFact]
    public void WrongNamesAndTypesAreRefusedInChildAggregateBinding()
    {
        using var space = Open(Builder().Build(NewProvider()));
        var query = space.Query<CqOrder>();
        foreach (var text in new[]
        {
            "Lines.aggregate(Unregistered, Amount, 10) ge 20",
            "Lines.aggregate(SumAbove, Amount) ge 20",
            "Lines.aggregate(SumAbove, Amount, 10, 11) ge 20",
            "Lines.aggregate(SumAbove, Amount, 'bad') ge 20",
        })
        {
            var parsed = SpoFilter.Parse<CqOrder>(text);
            var error = Assert.Throws<SpoQueryNotSupportedException>(() => query.Where(parsed).ToList());
            Assert.DoesNotContain("CASE WHEN", error.Message, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.Parse<CqOrder>("Lines.aggregate(SumAbove.fake, Amount, 10) ge 20"));
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.Parse<CqOrder>("Lines.aggregate(SumAbove'', Amount, 10) ge 20"));
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<CqLine>()
            .Select(row => SpoQueryFunctions.Call<long>("SumAbove", row.Amount, 10)).ToList());
    }

    [ConformanceFact]
    public void ChildOperandGrantsApplyToWhereSelectAndOrderBy()
    {
        var model = Builder().UseFieldAccess(new DenySecret()).Build(NewProvider());
        using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "reader"));
        var query = space.Query<CqOrder>();
        var parsed = SpoFilter.Parse<CqOrder>("Lines.aggregate(SumAbove, Secret, 10) ge 20");
        Assert.Equal(nameof(CqLine.Secret), Assert.Throws<SpoFieldNotGrantedException>(() => query.Where(parsed).ToList()).Property);
        Assert.Equal(nameof(CqLine.Secret), Assert.Throws<SpoFieldNotGrantedException>(() => query.Select(order =>
            SpoQueryFunctions.Aggregate<long, CqLine>(order.Lines, "SumAbove", line => new object?[] { line.Secret, 10 })).ToList()).Property);
        Assert.Equal(nameof(CqLine.Secret), Assert.Throws<SpoFieldNotGrantedException>(() => query.OrderBy(order =>
            SpoQueryFunctions.Aggregate<long, CqLine>(order.Lines, "SumAbove", line => new object?[] { line.Secret, 10 })).ToList()).Property);
    }

    private sealed class DenySecret : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == nameof(CqLine.Secret) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }
}
