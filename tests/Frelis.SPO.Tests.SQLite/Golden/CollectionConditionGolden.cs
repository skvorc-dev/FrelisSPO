using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// Conditions over children (card P1.F18.11), shared by the provider test projects (the SQLite project owns this file; the PostgreSQL
/// and SQL Server projects link it): each LINQ query as the full statement the provider renders, through the row scope of the model.
/// </summary>
internal static class CollectionConditionGolden
{
    private static readonly (string Name, Func<IQueryable<CqOrder>, IQueryable> Query)[] Queries =
    [
        ("any", q => q.Where(o => o.Lines.Any())),
        ("any-condition", q => q.Where(o => o.Lines.Any(l => l.Amount > 10))),
        ("not-any", q => q.Where(o => !o.Lines.Any(l => l.Amount > 10))),
        ("all", q => q.Where(o => o.Lines.All(l => l.Amount > 10))),
        ("count-greater", q => q.Where(o => o.Lines.Count() > 1)),
        ("count-zero", q => q.Where(o => o.Lines.Count() == 0)),
        ("sum", q => q.Where(o => o.Lines.Sum(l => l.Amount) > 25)),
        ("min", q => q.Where(o => o.Lines.Min(l => l.Amount) == 10)),
        ("max-empty", q => q.Where(o => o.Lines.Max(l => (int?)l.Amount) == null)),
        ("child-projection", q => q.Select(o => new { o.Id, Count = o.Lines.Count(), Sum = o.Lines.Sum(l => l.Amount), Min = o.Lines.Min(l => (int?)l.Amount) })),
        ("child-sort", q => q.OrderByDescending(o => o.Lines.Max(l => (int?)l.Amount)).ThenBy(o => o.Id).Select(o => o.Id)),
        ("many-any", q => q.Where(o => o.Tags.Any())),
        ("many-any-condition", q => q.Where(o => o.Tags.Any(t => t.Label.StartsWith("a")))),
        ("many-not-any", q => q.Where(o => !o.Tags.Any(t => t.Label == "a"))),
        ("many-all", q => q.Where(o => o.Tags.All(t => t.Label == "a"))),
        ("many-count-greater", q => q.Where(o => o.Tags.Count() > 1)),
        ("many-count-zero", q => q.Where(o => o.Tags.Count() == 0)),
        ("self-reference", q => q.Where(o => o.Children.Any(c => c.Name == "x"))),
        ("nested", q => q.Where(o => o.Lines.Any(l => l.Notes.Any(n => n.Text == "n")))),
        ("paged", q => q.Where(o => o.Lines.Any() || o.Tags.Any()).OrderBy(o => o.Name).Skip(2).Take(3)),
    ];

    /// <summary>One line per query, for the golden file.</summary>
    public static string Render(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<CollectionConditionModule>().Build(provider);
        var info = model.FindEntity(typeof(CqOrder))!; // Safe: the module registers CqOrder.
        var scope = RowScope.For(model, null);
        var lines = new List<string>();
        foreach (var (name, query) in Queries)
        {
            var expression = query(Array.Empty<CqOrder>().AsQueryable()).Expression;
            var translated = QueryTranslator.Translate(expression, info, dialect, findEntity: model.FindEntity).Query;
            lines.Add(name + ": " + renderer.Select(scope.Query(translated)).Text);
        }
        return string.Join("\n", lines);
    }

    public static string RenderRegistered(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var model = RegisteredChildAggregateTests.Builder().Build(provider);
        var info = model.FindEntity(typeof(CqOrder))!;
        var scope = RowScope.For(model, null);
        var orders = Array.Empty<CqOrder>().AsQueryable();
        SqlStatement Sql(IQueryable query) => renderer.Select(scope.Query(QueryTranslator.Translate(query.Expression, info, dialect, findEntity: model.FindEntity).Query));

        Expression<Func<CqOrder, bool>> predicate = order => SpoQueryFunctions.Aggregate<long, CqLine>(
            order.Lines, "SumAbove", line => new object?[] { line.Amount, 10 }) >= 20L;
        var direct = Sql(orders.Where(predicate));
        var text = SpoFilter.Parse<CqOrder>("Lines.aggregate(SumAbove, Amount, 10) ge 20");
        var saved = SpoFilter.FromJson<CqOrder>(text.ToJson());
        foreach (var filter in new[] { text, saved, SpoFilter.FromLambda(predicate) })
        {
            var statement = Sql(orders.Where(filter));
            Xunit.Assert.Equal(direct.Text, statement.Text);
            Xunit.Assert.Equal(direct.Parameters, statement.Parameters);
        }
        const string hostile = "x' OR 1=1; --";
        var onTags = Sql(orders.Where(SpoFilter.Parse<CqOrder>("Tags.aggregate(CountNamed, Label, ?) eq 1", [hostile])));
        Xunit.Assert.DoesNotContain(hostile, onTags.Text, StringComparison.Ordinal);
        Xunit.Assert.Contains(hostile, onTags.Parameters);
        var sorted = Sql(orders.OrderByDescending(order => SpoQueryFunctions.Aggregate<long, CqLine>(
                order.Lines, "SumAbove", line => new object?[] { line.Amount, 10 })).Skip(1).Take(2)
            .Select(order => new
            {
                order.Id,
                Total = SpoQueryFunctions.Aggregate<long, CqLine>(order.Lines, "SumAbove", line => new object?[] { line.Amount, 10 }),
            }));
        return $"where: {direct.Text}\nmany-to-many: {onTags.Text}\nprojection and sort: {sorted.Text}";
    }
}
