using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Frelis.SPO.Tests.Security;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F14.6 on PostgreSQL: the security query filter by company groups, recorded in the golden file.</summary>
public sealed class PostgreSqlSecurityFilterGoldenTests
{
    private static readonly SqlRenderer Renderer = new(PostgreSqlDialect.Instance, (_, value, _) => value ?? DBNull.Value);
    private static readonly Frelis.SPO.Provider.PostgreSQL.PostgreSqlProvider Provider = new(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1"));

    [Fact]
    public void TheSecurityFilterByCompanyGroupsMatchesTheGoldenFile() =>
        GoldenSql.VerifyText("security-filter", SecurityFilterGolden.Render(Renderer, PostgreSqlDialect.Instance, Provider));
}
