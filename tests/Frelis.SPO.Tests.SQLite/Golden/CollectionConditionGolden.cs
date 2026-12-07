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
}
