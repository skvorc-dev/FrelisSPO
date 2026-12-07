using Frelis.SPO.Abstractions.Query;
using System.Linq.Expressions;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// Queries through reference paths (card P1.F18.2), shared by the provider test projects (the SQLite project owns this file; the
/// PostgreSQL and SQL Server projects link it): each LINQ query as the full statement the provider renders.
/// </summary>
internal static class ReferencePathGolden
{
    private static readonly (string Name, Func<IQueryable<RpOrder>, IQueryable> Query)[] Queries =
    [
        ("one-level", q => q.Where(o => o.Customer!.Name == "ann")),
        ("two-levels", q => q.Where(o => o.Customer!.Country!.Name != "fr").OrderBy(o => o.Customer!.Country!.Name)),
        ("three-levels", q => q.Where(o => o.Customer!.Country!.Region!.Name.StartsWith("no")).OrderByDescending(o => o.Customer!.Rank)),
        ("path-used-twice", q => q.Where(o => o.Customer!.Name == "ann" || o.Customer!.Name == "bob").OrderBy(o => o.Customer!.Name)),
        ("reference-id", q => q.Where(o => o.Customer!.Country!.Id == 2)),
        ("paged", q => q.Where(o => o.Customer!.Rank < 4).OrderBy(o => o.Customer!.Name).Skip(1).Take(2)),
        ("grouped", q => q.GroupBy(o => o.Customer!.Country!.Name).Select(g => new { Country = g.Key, Count = g.Count(), Total = g.Sum(o => o.Total) })),
    ];

    /// <summary>One line per query, for the golden file.</summary>
    public static string Render(SqlRenderer renderer, SqlRenderer storingRenderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<ReferencePathModule>().Build(provider);
        var info = model.FindEntity(typeof(RpOrder))!; // Safe: the module registers RpOrder.
        var lines = new List<string>();
        foreach (var (name, query) in Queries)
        {
            var expression = query(Array.Empty<RpOrder>().AsQueryable()).Expression;
            var translated = QueryTranslator.Translate(expression, info, dialect, findEntity: model.FindEntity).Query;
            lines.Add(name + ": " + renderer.Select(Frelis.SPO.Core.ObjectSpace.RowScope.None.Query(translated)).Text);
        }
        // FindObject (card P1.F18.27): the predicate's joins, the key order and one row, as the ObjectSpace builds the statement.
        var finds = new (string Name, System.Linq.Expressions.Expression<Func<RpOrder, bool>> Predicate)[]
        {
            ("find-one-level", o => o.Customer!.Name == "ann"),
            ("find-two-levels", o => o.Customer!.Country!.Name != "fr"),
        };
        foreach (var (name, predicate) in finds)
        {
            var joins = new List<Frelis.SPO.Abstractions.Query.SpoReferenceJoin>();
            var where = QueryTranslator.TranslatePredicate(predicate, info, dialect, [], model.FindEntity, null, joins);
            var find = new Frelis.SPO.Abstractions.Query.SpoQuery(info.Table, where, [new Frelis.SPO.Abstractions.Query.SpoOrdering(info.Table.PrimaryKey[0], false)], null, 1)
            {
                Alias = QueryTranslator.PathAlias,
                References = [.. joins],
            };
            lines.Add(name + ": " + renderer.Select(Frelis.SPO.Core.ObjectSpace.RowScope.None.Query(find)).Text);
        }
        var hierarchy = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<ReferencePathHierarchyModule>().Build(provider);
        var holder = hierarchy.FindEntity(typeof(RpCreditHolder))!; // Safe: the module registers RpCreditHolder.
        var expressionWithHierarchy = Array.Empty<RpCreditHolder>().AsQueryable()
            .Where(h => h.Credit!.Original!.Total == 5).OrderBy(h => h.Credit!.Reason).Expression;
        var hierarchyQuery = QueryTranslator.Translate(expressionWithHierarchy, holder, dialect, findEntity: hierarchy.FindEntity).Query;
        lines.Add("hierarchy-target: " + storingRenderer.Select(Frelis.SPO.Core.ObjectSpace.RowScope.None.Query(hierarchyQuery)).Text);
        var inverse = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<ReferencePathInverseModule>().Build(provider);
        var owner = inverse.FindEntity(typeof(RpProfileOwner))!; // Safe: the module registers RpProfileOwner.
        var inverseExpression = Array.Empty<RpProfileOwner>().AsQueryable()
            .Where(SpoFilter.Parse<RpProfileOwner>("Profile.Name eq ?", ["sample"])).OrderBy("Profile.Name").Expression;
        var inverseQuery = QueryTranslator.Translate(inverseExpression, owner, dialect, findEntity: inverse.FindEntity).Query;
        lines.Add("inverse-one-to-one: " + renderer.Select(Frelis.SPO.Core.ObjectSpace.RowScope.None.Query(inverseQuery)).Text);
        return string.Join("\n", lines);
    }
}
