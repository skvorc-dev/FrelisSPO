using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F19.2 on PostgreSQL: the views of the view tests as the DDL the dialect renders, recorded in the golden files.</summary>
public sealed class PostgreSqlViewGoldenTests
{
    private static readonly Frelis.SPO.Provider.PostgreSQL.PostgreSqlProvider Provider = new(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1"));

    [Fact]
    public void TheCreateViewStatementsMatchTheGoldenFile() => GoldenSql.VerifyText("view-definitions", ViewGolden.Render(Provider));

    [Fact]
    public void TheDropViewStatementsMatchTheGoldenFile() => GoldenSql.VerifyText("view-drops", ViewGolden.RenderDrops(Provider));

    [Fact]
    public void TheScriptOfNewViewsMatchesTheGoldenFile() => GoldenSql.VerifyText("view-script", ViewGolden.RenderScript(Provider));

    [Fact]
    public void TheViewsWithConditionsOverChildrenMatchTheGoldenFile() => GoldenSql.VerifyText("view-child-scope", ViewGolden.RenderChildScope(Provider));
}
