using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.Security;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F14.6 on SQL Server: the security query filter by company groups, recorded in the golden file.</summary>
public sealed class SqlServerSecurityFilterGoldenTests
{
    private static readonly SqlServerDialect Dialect = new("dbo");
    private static readonly SqlRenderer Renderer = new(Dialect, (_, value, _) => value ?? DBNull.Value);
    private static readonly Frelis.SPO.Provider.SqlServer.SqlServerProvider Provider = new("Server=127.0.0.1,1;Connect Timeout=1");

    [Fact]
    public void TheSecurityFilterByCompanyGroupsMatchesTheGoldenFile() =>
        GoldenSql.VerifyText("security-filter", SecurityFilterGolden.Render(Renderer, Dialect, Provider));
}
