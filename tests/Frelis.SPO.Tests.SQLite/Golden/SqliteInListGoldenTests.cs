using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F5e.10 on SQLite.</summary>
public sealed class SqliteInListGoldenTests
{
    private static readonly SqlRenderer Renderer = new(SqliteDialect.Instance, Frelis.SPO.Provider.SQLite.Data.SqliteValueConverter.ToStored);

    private static readonly Frelis.SPO.Provider.SQLite.SqliteProvider Provider = new();

    [Fact]
    public void InListStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("in-lists", InListGolden.Render(Renderer, SqliteDialect.Instance, Provider));

    [Fact]
    public void AListThatFitsTheParameterLimitHasOneParameterPerValueAndOneBeyondItHasOne()
    {
        var fits = InListGolden.Long(Renderer, SqliteDialect.Instance, Provider, SqliteDialect.ParameterLimit - 8);
        Assert.Contains(" IN (", fits, StringComparison.Ordinal);
        Assert.DoesNotContain("json_each(", fits, StringComparison.Ordinal);
        Assert.Contains("json_each(", InListGolden.Long(Renderer, SqliteDialect.Instance, Provider, SqliteDialect.ParameterLimit + 1), StringComparison.Ordinal);
    }
}
