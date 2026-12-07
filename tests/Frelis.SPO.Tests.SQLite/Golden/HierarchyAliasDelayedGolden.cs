using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// Delayed and alias properties in an inheritance hierarchy (card P1.F5e.5 item 6, D-105): each statement as the provider renders it, one line per case. A read of
/// whole rows of any class selects every delayed column of the hierarchy as NULL in its place; the load of a value names its column, on the table that stores it,
/// joined as the class's read is; an alias of a class above the queried one is its expression written out over the columns of the joined read.
/// </summary>
internal static class HierarchyAliasDelayedGolden
{
    public static string Render(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<HierarchyDelayedModule>().Build(provider);
        var scope = Frelis.SPO.Core.ObjectSpace.RowScope.For(model, null);
        // Safe: the module registers these classes.
        Frelis.SPO.Core.ObjectSpace.EntityInfo Info<T>() => model.FindEntity(typeof(T))!;
        SchemaTable View<T>() => Info<T>().Table;
        var byNumber = new SpoOrdering("Number", false);
        var keys = new SpoKeyInPredicate(["Id"], [[new Guid("0195f3a0-0000-7000-8000-0000000000c1")], [new Guid("0195f3a0-0000-7000-8000-0000000000c2")]]);
        var amendments = View<HdAmendment>();
        string Translate<T>(Func<IQueryable<T>, IQueryable> query)
        {
            var translated = QueryTranslator.Translate(query(Array.Empty<T>().AsQueryable()).Expression, Info<T>(), dialect, findEntity: model.FindEntity).Query;
            return renderer.Select(scope.Query(translated)).Text;
        }
        var lines = new List<string>
        {
            "root-query: " + renderer.Select(scope.Query(new SpoQuery(View<HdDoc>(), null, [byNumber], null, 10))).Text,
            "own-query: " + renderer.Select(scope.Query(new SpoQuery(amendments, null, [byNumber], null, 10))).Text,
            "own-select-by-key: " + renderer.ReadRow(scope.KeyedTable(amendments),
                [(amendments.Columns.First(c => c.Name == "Id"), new Guid("0195f3a0-0000-7000-8000-0000000000c1"))]).Text,
            "own-load: " + renderer.Select(scope.Query(new SpoQuery(amendments, keys, [], null, null, ["Id", "Change"]))).Text,
            "middle-load: " + renderer.Select(scope.Query(new SpoQuery(View<HdContract>(), keys, [], null, null, ["Id", "Pdf"]))).Text,
            "parent-table-load: " + renderer.Select(scope.Query(new SpoQuery(View<HdLetter>(), keys, [], null, null, ["Id", "Scan"]))).Text,
            "root-load: " + renderer.Select(scope.Query(new SpoQuery(View<HdDoc>(), keys, [], null, null, ["Id", "Body"]))).Text,
            "alias-root: " + Translate<HdDoc>(q => q.Where(d => d.IsOpenBig)),
            "alias-inherited: " + Translate<HdAmendment>(q => q.Where(a => a.IsLate && a.IsMulti && a.IsOpenBig && a.Number != "x'; DROP TABLE t; --")),
            "alias-oftype: " + Translate<HdDoc>(q => q.OfType<HdContract>().Where(c => c.IsMulti)),
        };
        return string.Join("\n", lines);
    }
}
