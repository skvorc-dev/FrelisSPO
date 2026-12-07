using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F5e.5 on SQL Server: delayed and alias properties in an inheritance hierarchy.</summary>
public sealed class SqlServerHierarchyAliasDelayedGoldenTests
{
    private static readonly ISqlDialect Dialect = new Frelis.SPO.Provider.SqlServer.Sql.SqlServerDialect("dbo");
    private static readonly SqlRenderer Renderer = new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1").Renderer;

    [Fact]
    public void HierarchyDelayedAndAliasStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("hierarchy-delayed-alias", HierarchyAliasDelayedGolden.Render(Renderer, Dialect, new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1")));
}
