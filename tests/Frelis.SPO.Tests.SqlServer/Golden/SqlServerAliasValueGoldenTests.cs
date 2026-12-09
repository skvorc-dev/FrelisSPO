using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F5e.2b on SQL Server.</summary>
public sealed class SqlServerAliasValueGoldenTests
{
    private static readonly ISqlDialect Dialect = new Frelis.SPO.Provider.SqlServer.Sql.SqlServerDialect("dbo");
    private static readonly SqlRenderer Renderer = new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1").Renderer;

    [Fact]
    public void ValueAliasStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("alias-values", AliasValueGolden.Render(Renderer, Dialect,
            new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1")));

    [Fact]
    public void WiderScalarAliasStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("alias-wider-scalars", AliasValueGolden.RenderWider(Renderer, Dialect,
            new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1")));

    [Fact]
    public void ChildAliasStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("alias-child-collections", AliasValueGolden.RenderChildren(Renderer, Dialect,
            new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1")));
}
