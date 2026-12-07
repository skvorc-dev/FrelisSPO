using System.Globalization;
using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// The statements of <c>ToPageAfter</c> (card P1.F18.4), shared by the provider test projects (the SQLite project owns this file; the others
/// link it): the keyset condition of each shape as the full statement the provider renders. The row-value form shows on SQLite and PostgreSQL
/// only; SQL Server, and every shape with a nullable key, a mixed direction or a collated text, takes the expanded form.
/// </summary>
internal static class KeysetGolden
{
    // A null at the first key makes the null bucket case; otherwise every key has a value.
    private static readonly (string Name, Func<IQueryable<KsRow>, IQueryable<KsRow>> Source, bool NullFirst)[] Cases =
    [
        ("first-page", q => q.OrderBy(r => r.Bucket).ThenBy(r => r.Id), false),
        ("row-values-ascending", q => q.OrderBy(r => r.Bucket).ThenBy(r => r.Id), false),
        ("row-values-descending", q => q.OrderByDescending(r => r.Bucket).ThenByDescending(r => r.Id), false),
        ("text-and-id", q => q.OrderBy(r => r.Bucket).ThenBy(r => r.Name), false),
        ("nullable-ascending-after-value", q => q.OrderBy(r => r.Score), false),
        ("nullable-ascending-after-null", q => q.OrderBy(r => r.Score), true),
        ("nullable-descending-after-value", q => q.OrderByDescending(r => r.Due), false),
        ("nullable-descending-after-null", q => q.OrderByDescending(r => r.Due), true),
        ("mixed-three-keys", q => q.OrderBy(r => r.Bucket).ThenByDescending(r => r.Score).ThenBy(r => r.Name), false),
        ("declared-collation", q => q.OrderBy(r => r.Word).ThenBy(r => r.Title), false),
        ("explicit-collation", q => q.OrderBy(r => r.Title, StringComparer.Create(CultureInfo.GetCultureInfo("hr-HR"), false)), false),
        ("reference-path-after-null", q => q.OrderBy(r => r.Region!.Name).ThenByDescending(r => r.Bucket), true),
        ("reference-path-after-value", q => q.OrderBy(r => r.Region!.Name).ThenByDescending(r => r.Bucket), false),
        ("repeated-keys-left-out", q => q.OrderBy(r => r.Score).ThenBy(r => r.Bucket).ThenByDescending(r => r.Score).ThenBy(r => r.Bucket), false),
        ("filtered", q => q.Where(r => r.Bucket != 2 && r.Name != "x").OrderBy(r => r.Score).ThenBy(r => r.Bucket), false),
    ];

    /// <summary>One line per case; the page size is a parameter, the cursor's values are parameters.</summary>
    public static string Render(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<CursorPagingModule>().Build(provider);
        var info = model.FindEntity(typeof(KsRow))!; // Safe: the module registers KsRow.
        var lines = new List<string>();
        foreach (var (name, source, nullFirst) in Cases)
        {
            var query = QueryTranslator.Translate(source(Array.Empty<KsRow>().AsQueryable()).Expression, info, dialect, findEntity: model.FindEntity, collations: model.OrderingCollations).Query;
            var keys = Keyset.KeysOf(query, dialect);
            var where = name == "first-page"
                ? query.Where
                : Both(query.Where, Keyset.After(keys, [.. keys.Select((key, i) => i == 0 && nullFirst && key.Nullable ? null : Sample(key.Schema))], dialect));
            lines.Add(name + ": " + renderer.Select(Frelis.SPO.Core.ObjectSpace.RowScope.None.Query(query with { Where = where, Take = 51 })).Text);
        }
        return string.Join("\n", lines);
    }

    /// <summary>The two statements of a server-mode collection (card P1.F18.7b): the page next to a cached page by keyset, and a jump by offset.</summary>
    public static string RenderServerCollection(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<CursorPagingModule>().Build(provider);
        var info = model.FindEntity(typeof(KsRow))!; // Safe: the module registers KsRow.
        IQueryable<KsRow> ordered = Array.Empty<KsRow>().AsQueryable().Where(r => r.Bucket != 2).OrderBy(r => r.Bucket).ThenBy(r => r.Name);
        var neighbor = QueryTranslator.Translate(ordered.Expression, info, dialect, findEntity: model.FindEntity, collations: model.OrderingCollations).Query;
        var keys = Keyset.KeysOf(neighbor, dialect);
        var after = Keyset.After(keys, [.. keys.Select(static key => Sample(key.Schema))], dialect);
        var jump = QueryTranslator.Translate(ordered.Skip(300).Take(100).Expression, info, dialect, findEntity: model.FindEntity, collations: model.OrderingCollations).Query;
        return "neighbor-page-by-keyset: " + renderer.Select(neighbor with { Where = Both(neighbor.Where, after), Take = 101 }).Text
            + "\njump-by-offset: " + renderer.Select(jump).Text;
    }

    private static SpoPredicate Both(SpoPredicate? left, SpoPredicate right) => left is null ? right : new SpoAndPredicate(left, right);

    private static object Sample(SchemaColumn column) => column.StorageType switch
    {
        SpoStorageType.Int32 => 7,
        SpoStorageType.Guid => Guid.Parse("0199e3a0-5f10-7c2e-9d41-6b8a2f3c4d01"),
        SpoStorageType.String => "m",
        SpoStorageType.DateTime => new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
        _ => throw new ArgumentOutOfRangeException(nameof(column)),
    };
}
