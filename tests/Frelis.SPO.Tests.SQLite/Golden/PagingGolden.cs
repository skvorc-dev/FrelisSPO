using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// The statements of <c>ToPage</c> (card P1.F18.3), shared by the provider test projects (the SQLite project owns this file; the others
/// link it): the page's rows, the count and the totals as the full statements the provider renders.
/// </summary>
internal static class PagingGolden
{
    private static readonly (string Name, Func<IQueryable<PgRow>, IQueryable<PgRow>> Source)[] Sources =
    [
        ("plain", q => q.OrderBy(r => r.Name)),
        ("filtered", q => q.Where(r => r.Bucket > 1 && r.Name != "x").OrderByDescending(r => r.Amount)),
        ("two-keys", q => q.OrderBy(r => r.Bucket).ThenBy(r => r.Name)),
    ];

    /// <summary>One line per statement, for the golden file; <paramref name="page"/> and <paramref name="size"/> become parameters.</summary>
    public static string Render(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<PagingModule>()
            .UseStorageFormats(new Frelis.SPO.Abstractions.Schema.SpoStorageFormats { Decimal = Frelis.SPO.Abstractions.Schema.SpoDecimalFormat.ScaledInteger }).Build(provider);
        var info = model.FindEntity(typeof(PgRow))!; // Safe: the module registers PgRow.
        var lines = new List<string>();
        foreach (var (name, source) in Sources)
        {
            var query = source(Array.Empty<PgRow>().AsQueryable());
            var items = query.Skip(100).Take(51);
            lines.Add(name + " items: " + renderer.Select(Translate(items.Expression)).Text);
            lines.Add(name + " count: " + renderer.Count(Translate(Expression.Call(typeof(Queryable), nameof(Queryable.LongCount), [typeof(PgRow)], query.Expression))).Text);
            lines.Add(name + " totals: " + renderer.Select(Translate(Totals(query, t => new { Sum = t.Sum(r => r.Amount), Count = t.Count(), Max = t.Max(r => r.Bucket) }))).Text);
        }
        var grouped = Array.Empty<PgRow>().AsQueryable().GroupBy(r => r.Bucket).Select(g => new { Bucket = g.Key, Rows = g.Count() }).OrderBy(g => g.Bucket);
        lines.Add("grouped count: " + renderer.Count(Translate(Expression.Call(typeof(Queryable), nameof(Queryable.LongCount), [grouped.ElementType], grouped.Expression))).Text);
        var ordered = Array.Empty<PgRow>().AsQueryable().OrderBy(r => r.Bucket);
        var last = Expression.Call(typeof(Queryable), nameof(Queryable.Last), [typeof(PgRow)], ordered.Expression);
        var at = Expression.Call(typeof(Queryable), nameof(Queryable.ElementAt), [typeof(PgRow)], ordered.Expression, Expression.Constant(3));
        Expression<Func<PgRow, bool>> positive = r => r.Bucket > 0;
        var all = Expression.Call(typeof(Queryable), nameof(Queryable.All), [typeof(PgRow)], ordered.Expression, Expression.Quote(positive));
        var names = ordered.Select(r => r.Name);
        var contains = Expression.Call(typeof(Queryable), nameof(Queryable.Contains), [typeof(string)], names.Expression, Expression.Constant("x"));
        lines.Add("last: " + renderer.Select(Translate(last) with { Take = 1 }).Text);
        lines.Add("element at: " + renderer.Select(Translate(at) with { Take = 1 }).Text);
        lines.Add("all counterexample: " + renderer.Exists(Translate(all)).Text);
        lines.Add("contains: " + renderer.Exists(Translate(contains)).Text);
        return string.Join("\n", lines);

        // The expression ToPage hands the translator for the totals: the marker call over the page's query (the anonymous type stays typed).
        Expression Totals<TTotals>(IQueryable<PgRow> query, Expression<Func<IQueryable<PgRow>, TTotals>> totals) =>
            Expression.Call(typeof(Paging), nameof(Paging.TotalsOf), [typeof(PgRow), typeof(TTotals)], query.Expression, Expression.Quote(totals));

        SpoQuery Translate(Expression expression) => QueryTranslator.Translate(expression, info, dialect, findEntity: model.FindEntity).Query;
    }
}
