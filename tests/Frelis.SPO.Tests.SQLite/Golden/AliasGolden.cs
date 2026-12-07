using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Sql;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// Alias properties in a condition (card P1.F5e.2a, D-105): each LINQ query as the full statement the provider renders. An alias gives the SQL of its
/// expression written out, with the constants as parameters.
/// </summary>
internal static class AliasGolden
{
    private static readonly (string Name, Func<IQueryable<AlOrder>, IQueryable> Query)[] Queries =
    [
        ("alias-where", q => q.Where(o => o.IsOpenUnpaid)),
        ("alias-negated", q => q.Where(o => !o.IsShort)),
        ("alias-combined", q => q.Where(o => o.IsBigOrNotOpen && o.Name != "x'; DROP TABLE t; --").OrderBy(o => o.Id)),
        ("alias-null-check", q => q.Where(o => o.HasNoReservation || o.IsPaid)),
        ("alias-text-negated", q => q.Where(SpoFilter.Parse<AlOrder>("not IsShort"))),
        ("alias-text-combined", q => q.Where(SpoFilter.Parse<AlOrder>("IsBigOrNotOpen and Name ne ?", ["x'; DROP TABLE t; --"])).OrderBy(o => o.Id)),
        ("alias-json-null-check", q => q.Where(SpoFilter.FromJson<AlOrder>("{\"logic\":\"or\",\"filters\":[{\"alias\":\"HasNoReservation\"},{\"alias\":\"IsPaid\"}]}"))),
        ("alias-written-out", q => q.Where(o => o.State == AlState.Open && !o.Paid)),
    ];

    public static string Render(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<AliasModule>().Build(provider);
        var info = model.FindEntity(typeof(AlOrder))!; // Safe: the module registers AlOrder.
        var lines = new List<string>();
        foreach (var (name, query) in Queries)
        {
            var expression = query(Array.Empty<AlOrder>().AsQueryable()).Expression;
            var translated = QueryTranslator.Translate(expression, info, dialect, findEntity: model.FindEntity).Query;
            lines.Add(name + ": " + renderer.Select(Frelis.SPO.Core.ObjectSpace.RowScope.None.Query(translated)).Text);
        }
        return string.Join("\n", lines);
    }
}

/// <summary>Card P1.F5e.2a on SQLite.</summary>
public sealed class SqliteAliasGoldenTests
{
    private static readonly SqlRenderer Renderer = new(SqliteDialect.Instance, (_, value, _) => value ?? DBNull.Value);

    [Fact]
    public void AliasesInAConditionMatchTheGoldenFileAndTheExpressionWrittenOut() =>
        GoldenSql.VerifyText("alias-conditions", AliasGolden.Render(Renderer, SqliteDialect.Instance, new Frelis.SPO.Provider.SQLite.SqliteProvider()));
}
