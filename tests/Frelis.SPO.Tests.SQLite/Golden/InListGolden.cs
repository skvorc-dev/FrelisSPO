using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// <c>IN</c> lists (card P1.F5e.10, D-105): each <c>Contains</c> over a local list, and the <see cref="SpoFilter"/> in-list form, as the full statement the
/// provider renders. Every value is a parameter, also the ones that look like SQL; an empty list is a constant, never <c>IN ()</c>.
/// </summary>
internal static class InListGolden
{
    private static readonly Guid One = new("0199c000-0000-7000-8000-000000000001");
    private static readonly Guid Two = new("0199c000-0000-7000-8000-000000000002");

    public static string Render(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var model = new SpoModelBuilder().AddModule<QueryModule>().Build(provider);
        var scope = RowScope.For(model, null);
        // Safe: QueryModule registers Product.
        var info = model.FindEntity(typeof(Product))!;

        string SelectOf(Func<IQueryable<Product>, IQueryable> query)
        {
            var translated = QueryTranslator.Translate(query(Array.Empty<Product>().AsQueryable()).Expression, info, dialect, findEntity: model.FindEntity);
            return renderer.Select(scope.Query(translated.Query)).Text;
        }

        int[] quantities = [1, 3, 5];
        List<int?> ratings = [5, null, 3];
        List<int?> onlyNull = [null];
        List<Tier> tiers = [Tier.Gold, Tier.Basic];
        string[] names = ["alpha", "x'; DROP TABLE t; --", "a%b", "/* c */ OR 1=1"];
        Guid[] ids = [One, Two];
        HashSet<string?> notes = ["it's", null];
        var none = new List<int>();

        var lines = new List<string>
        {
            "int-array: " + SelectOf(q => q.Where(x => quantities.Contains(x.Qty))),
            "int-list-negated: " + SelectOf(q => q.Where(x => !quantities.ToList().Contains(x.Qty))),
            "nullable-with-null: " + SelectOf(q => q.Where(x => ratings.Contains(x.Rating))),
            "nullable-only-null: " + SelectOf(q => q.Where(x => onlyNull.Contains(x.Rating))),
            "nullable-with-null-negated: " + SelectOf(q => q.Where(x => !ratings.Contains(x.Rating))),
            "enum: " + SelectOf(q => q.Where(x => tiers.Contains(x.Level))),
            "string-injection: " + SelectOf(q => q.Where(x => names.Contains(x.Name)).OrderBy(x => x.Qty)),
            "string-nullable-set: " + SelectOf(q => q.Where(x => notes.Contains(x.Note))),
            "guid-key: " + SelectOf(q => q.Where(x => ids.Contains(x.Id))),
            "empty: " + SelectOf(q => q.Where(x => none.Contains(x.Qty))),
            "empty-negated: " + SelectOf(q => q.Where(x => !none.Contains(x.Qty))),
            "with-other-conditions: " + SelectOf(q => q.Where(x => (quantities.Contains(x.Qty) || x.Active) && x.Name != "x")),
            "enumerable-form: " + SelectOf(q => q.Where(x => Enumerable.Contains(names, x.Name))),
            "filter-text: " + SelectOf(q => q.Where(SpoFilter.Parse<Product>("Qty in (1, 3) and Name in ('a', 'x''; DROP TABLE t; --')"))),
            "filter-lambda: " + SelectOf(q => q.Where(SpoFilter.FromLambda<Product>(x => ratings.Contains(x.Rating)))),
        };
        // Card P1.F5e.10b: lists longer than the parameter limit, as the one parameter the provider carries them with.
        var count = provider.MaxParameters + 1;
        var longQuantities = Enumerable.Range(1, count).ToArray();
        var longRatings = longQuantities.Select(static i => (int?)i).Append(null).ToArray();
        var longNames = longQuantities.Select(static i => "x'; DROP TABLE t; --" + i).ToArray();
        var longIds = longQuantities.Select(static _ => Guid.CreateVersion7()).ToArray();
        var longStamps = longQuantities.Select(static i => new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i)).ToArray();
        lines.AddRange(
        [
            "long-int: " + SelectOf(q => q.Where(x => longQuantities.Contains(x.Qty))),
            "long-nullable-with-null-negated: " + SelectOf(q => q.Where(x => !longRatings.Contains(x.Rating))),
            "long-string: " + SelectOf(q => q.Where(x => longNames.Contains(x.Name))),
            "long-guid-key: " + SelectOf(q => q.Where(x => longIds.Contains(x.Id))),
            "long-datetime: " + SelectOf(q => q.Where(x => longStamps.Contains(x.Stamp))),
            "long-with-other-conditions: " + SelectOf(q => q.Where(x => longQuantities.Contains(x.Qty) && x.Name != "x")),
        ]);
        return string.Join("\n", lines);
    }

    /// <summary>The statement of a list of <paramref name="count"/> integers; a list the provider cannot carry is refused with the typed error.</summary>
    public static string Long(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider, int count)
    {
        var model = new SpoModelBuilder().AddModule<QueryModule>().Build(provider);
        var scope = RowScope.For(model, null);
        // Safe: QueryModule registers Product.
        var info = model.FindEntity(typeof(Product))!;
        var values = Enumerable.Range(1, count).ToArray();
        var translated = QueryTranslator.Translate(Array.Empty<Product>().AsQueryable().Where(x => values.Contains(x.Qty)).Expression, info, dialect, findEntity: model.FindEntity);
        return renderer.Select(scope.Query(translated.Query)).Text;
    }
}
