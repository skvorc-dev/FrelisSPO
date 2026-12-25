using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// A server keeps and computes its own decimals, so <see cref="SpoDecimalFormat.ScaledInteger"/> must not change one character of its SQL
/// or one parameter value (#557). Needs no database.
/// </summary>
public static class ScaledDecimalSql
{
    public static void IsTheSameWithAndWithoutTheSetting(ISpoProvider provider)
    {
        var renderer = new SqlRenderer(((ISqlDialectProvider)provider).Dialect, static (_, value, _) => value ?? DBNull.Value);
        var without = Statements(renderer, provider, new SpoStorageFormats { DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc });
        var with = Statements(renderer, provider, new SpoStorageFormats { DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc, Decimal = SpoDecimalFormat.ScaledInteger });
        Assert.Equal(without, with);
        Assert.Contains(without, static line => line.Contains("0.005", StringComparison.Ordinal));
    }

    private static List<string> Statements(SqlRenderer renderer, ISpoProvider provider, SpoStorageFormats formats)
    {
        var info = new SpoModelBuilder().AddModule<ParityModule>().UseStorageFormats(formats).Build(provider).FindEntity(typeof(ParityRow))!;
        var dialect = ((ISqlDialectProvider)provider).Dialect;
        var rows = Array.Empty<ParityRow>().AsQueryable();
        IQueryable[] queries =
        [
            rows.Where(x => x.M + 0.005m == 0.055m),
            rows.Where(x => x.M - 0.001m < 0m),
            rows.Where(x => x.M * 0.5m == 1.25m),
            rows.Where(x => x.M * x.J < 0m),
            rows.Where(x => x.M + x.NM == 5m),
            rows.Where(x => x.CoalM > 1m),
            rows.Where(x => x.AbsM == 2.5m),
            rows.OrderBy(x => x.NM + x.M),
            rows.Select(x => new { V = x.M + 0.005m, W = x.M * x.NM }),
            rows.Where(x => x.J > 0).GroupBy(x => x.J).Where(g => g.Sum(y => y.NM) == 0m).Select(g => new { g.Key, S = g.Sum(y => y.M) }),
        ];
        return [.. queries.Select(query =>
        {
            var statement = renderer.Select(QueryTranslator.Translate(query.Expression, info, dialect).Query);
            return statement.Text + " | " + string.Join(", ", statement.Parameters.Select(static p => Convert.ToString(p, System.Globalization.CultureInfo.InvariantCulture)));
        })];
    }
}
