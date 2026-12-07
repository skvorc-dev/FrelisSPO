using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F5e.10 on SQL Server (2100 parameters in a command).</summary>
public sealed class SqlServerInListGoldenTests
{
    private static readonly ISqlDialect Dialect = new Frelis.SPO.Provider.SqlServer.Sql.SqlServerDialect("dbo");
    private static readonly Frelis.SPO.Provider.SqlServer.SqlServerProvider Provider = new("Server=127.0.0.1,1;Connect Timeout=1");
    private static readonly SqlRenderer Renderer = Provider.Renderer;

    [Fact]
    public void InListStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("in-lists", InListGolden.Render(Renderer, Dialect, Provider));

    [Fact]
    public void AListThatFitsTheParameterLimitHasOneParameterPerValueAndOneBeyondItHasOne()
    {
        var fits = InListGolden.Long(Renderer, Dialect, Provider, Frelis.SPO.Provider.SqlServer.Sql.SqlServerDialect.ParameterLimit - 8);
        Assert.Contains(" IN (", fits, StringComparison.Ordinal);
        Assert.DoesNotContain("OPENJSON(", fits, StringComparison.Ordinal);
        Assert.Contains("OPENJSON(", InListGolden.Long(Renderer, Dialect, Provider, Frelis.SPO.Provider.SqlServer.Sql.SqlServerDialect.ParameterLimit + 1), StringComparison.Ordinal);
    }
}
