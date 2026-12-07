using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Sql;
using Frelis.SPO.Tests.Security;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F14.6 on SQLite: the security query filter by company groups, recorded in the golden file.</summary>
public sealed class SqliteSecurityFilterGoldenTests
{
    private static readonly SqlRenderer Renderer = new(SqliteDialect.Instance, (_, value, _) => value ?? DBNull.Value);
    private static readonly Frelis.SPO.Provider.SQLite.SqliteProvider Provider = new();

    [Fact]
    public void TheSecurityFilterByCompanyGroupsMatchesTheGoldenFile() =>
        GoldenSql.VerifyText("security-filter", SecurityFilterGolden.Render(Renderer, SqliteDialect.Instance, Provider));
}
