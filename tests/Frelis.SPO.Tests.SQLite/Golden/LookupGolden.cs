using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.Golden;

/// <summary>The statements of <c>ToLookupList</c> (card P1.F18.5c), shared by the provider test projects (the SQLite project owns this file).</summary>
internal static class LookupGolden
{
    public static string Render(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<LookupModule>().Build(provider);
        var info = model.FindEntity(typeof(LkCustomer))!; // Safe: the module registers LkCustomer.
        var lines = new List<string>();
        var rows = Array.Empty<LkCustomer>().AsQueryable();
        foreach (var (name, query) in new (string, IQueryable<LkCustomer>)[] { ("default-order", rows), ("filtered-ordered", rows.Where(c => c.Rank > 1).OrderByDescending(c => c.Rank)) })
        {
            var translated = QueryTranslator.Translate(Lookup.Compose<LkCustomer, Guid>(query, typeof(LkCustomer).GetProperty(nameof(LkCustomer.Name))!).Expression, info, dialect, findEntity: model.FindEntity).Query;
            lines.Add(name + ": " + renderer.Select(translated).Text);
        }
        return string.Join("\n", lines);
    }
}
