using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// The leaf kinds of the null rule (card P1.F18.1), shared by the provider test projects (the SQLite project owns this file; the
/// PostgreSQL and SQL Server projects link it): each leaf and NOT over it, as the WHERE clause the provider renders.
/// </summary>
internal static class NullRuleGolden
{
    /// <summary>One line per leaf and one per negated leaf, for the golden file.</summary>
    public static string Render(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var info = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<NullRuleModule>().Build(provider).FindEntity(typeof(NrRow))!; // Safe: the module registers NrRow.
        var lines = new List<string>();
        foreach (var leaf in NullRuleLeaf.All)
        {
            foreach (var (name, filter) in new[] { (leaf.Name, leaf.Filter), ("not " + leaf.Name, leaf.Filter.Not()) })
            {
                var predicate = FilterRenderer.Render(filter, info, null, dialect, provider.Name);
                var sql = renderer.Select(new SpoQuery(info.Table, predicate, [], null, null, ["Id"])).Text;
                lines.Add(name + ": " + sql[(sql.IndexOf(" WHERE ", StringComparison.Ordinal) + 7)..]);
            }
        }
        return string.Join("\n", lines);
    }
}
