using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// Complex value types (card P1.F2b.12), shared by the provider test projects (the SQLite project owns this file; the others link it): the
/// update of one changed member as one column, and the queries over members and whole values as the statements the provider renders.
/// </summary>
internal static class ValueTypeGolden
{
    private static readonly VtAddress Home = new("1 Main St", "Zagreb", null);

    private static readonly (string Name, Func<IQueryable<VtCustomer>, IQueryable<VtCustomer>> Query)[] Queries =
    [
        ("member-filter", q => q.Where(c => c.ShipTo.City == "Zagreb" && c.ShipTo.Street != "x")),
        ("member-of-nullable", q => q.Where(c => c.BillTo!.Value.City == "Split")),
        ("member-like", q => q.Where(c => c.ShipTo.Street.Contains("100%_"))),
        ("member-sort", q => q.OrderBy(c => c.ShipTo.City).ThenByDescending(c => c.ShipTo.Street)),
        ("whole-equal", q => q.Where(c => c.ShipTo == Home)),
        ("whole-not-equal", q => q.Where(c => c.ShipTo != Home)),
        ("null-test", q => q.Where(c => c.BillTo == null)),
        ("not-null-test", q => q.Where(c => c.BillTo != null)),
        ("has-value", q => q.Where(c => c.BillTo.HasValue)),
    ];

    /// <summary>One line per statement, for the golden file.</summary>
    public static string Render(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<ValueTypeModule>().Build(provider);
        var info = model.FindEntity(typeof(VtCustomer))!; // Safe: the module registers VtCustomer.
        var lines = new List<string>();

        // Only the changed member's column is in the SET list; the key is the only other term.
        var table = info.Table;
        var city = table.Columns.Single(c => c.Name == "ShipTo_City");
        var key = table.Columns.Single(c => c.Name == "Id");
        lines.Add("update-one-member: " + renderer.Update(table, [(city, "x")], [(key, Guid.Empty)], null).Text);

        foreach (var (name, query) in Queries)
            lines.Add(name + ": " + renderer.Select(Translate(query(Array.Empty<VtCustomer>().AsQueryable()).Expression)).Text);
        lines.Add("group: " + renderer.Select(Translate(Array.Empty<VtCustomer>().AsQueryable().GroupBy(c => c.ShipTo.City).Select(g => new { City = g.Key, Count = g.Count() }).Expression)).Text);
        lines.Add("project-member: " + renderer.Select(Translate(Array.Empty<VtCustomer>().AsQueryable().Select(c => c.ShipTo.City).Expression)).Text);
        lines.Add("project-whole: " + renderer.Select(Translate(Array.Empty<VtCustomer>().AsQueryable().Select(c => c.ShipTo).Expression)).Text);
        lines.Add("filter-text: " + renderer.Select(Translate(Array.Empty<VtCustomer>().AsQueryable().Where(SpoFilter.Parse<VtCustomer>("ShipTo.City eq 'Zagreb' and ShipTo.Note eq null")).Expression)).Text);
        return string.Join("\n", lines);

        SpoQuery Translate(Expression expression) => QueryTranslator.Translate(expression, info, dialect, findEntity: model.FindEntity).Query;
    }
}
