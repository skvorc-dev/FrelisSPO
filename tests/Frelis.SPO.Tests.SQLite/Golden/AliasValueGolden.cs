using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// Value aliases (card P1.F5e.2b, D-83): each statement as the provider renders it, one line per case,
/// covering <c>Where</c>, <c>OrderBy</c>, <c>Select</c>, <c>GroupBy</c>, and <c>Sum</c> over arithmetic,
/// <c>?:</c>, <c>??</c>, alias-over-alias, and bounded integer expressions.
/// </summary>
internal static class AliasValueGolden
{
    public static string Render(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var model = new SpoModelBuilder()
            .AddModule<AvModule>()
            .UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger })
            .Build(provider);
        var scope = RowScope.For(model, null);
        // Safe: AvModule registers AvOrder.
        var info = model.FindEntity(typeof(AvOrder))!;

        string SelectOf(Func<IQueryable<AvOrder>, IQueryable> query)
        {
            var translated = QueryTranslator.Translate(query(Array.Empty<AvOrder>().AsQueryable()).Expression, info, dialect, findEntity: model.FindEntity);
            return renderer.Select(scope.Query(translated.Query)).Text;
        }

        string SumOf(Expression<Func<AvOrder, decimal>> selector)
        {
            var source = Array.Empty<AvOrder>().AsQueryable();
            var call = Expression.Call(
                typeof(Queryable),
                nameof(Queryable.Sum),
                [typeof(AvOrder)],
                source.Expression,
                Expression.Quote(selector));
            var translated = QueryTranslator.Translate(call, info, dialect, findEntity: model.FindEntity);
            return renderer.Aggregate(scope.Query(translated.Query), SpoAggregate.Sum, string.Empty, out _).Text;
        }

        var lines = new List<string>
        {
            "where-arithmetic: " + SelectOf(q => q.Where(x => x.FinalAmount > 50m)),
            "where-conditional-coalesce: " + SelectOf(q => q.Where(x => x.Tier == "VIP" && x.DisplayName != "x'; DROP TABLE AvOrder; --")),
            "where-int-range: " + SelectOf(q => q.Where(x => x.NarrowedScore >= 500)),
            "order-by: " + SelectOf(q => q.OrderByDescending(x => x.FinalAmount).ThenBy(x => x.Tier)),
            "select: " + SelectOf(q => q.Select(x => new { x.Net, x.Tier, x.BoundedTotalUnits, x.DisplayName })),
            "group-by: " + SelectOf(q => q.GroupBy(x => x.Tier).Select(g => new { Tier = g.Key, Count = g.Count(), Sum = g.Sum(x => x.FinalAmount) })),
            "group-by-having-order-page: " + SelectOf(q => q.GroupBy(x => x.Tier).Where(g => g.Count() > 1)
                .Select(g => new { Tier = g.Key, Sum = g.Sum(x => x.FinalAmount), Top = g.Max(x => x.Net) }).OrderByDescending(x => x.Tier).Skip(1).Take(2)),
            "sum: " + SumOf(x => x.FinalAmount),
        };
        return string.Join("\n", lines);
    }
}
