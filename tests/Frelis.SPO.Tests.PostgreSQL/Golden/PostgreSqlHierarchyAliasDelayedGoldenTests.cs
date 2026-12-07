using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F5e.5 on PostgreSQL: delayed and alias properties in an inheritance hierarchy.</summary>
public sealed class PostgreSqlHierarchyAliasDelayedGoldenTests
{
    private static readonly ISqlDialect Dialect = Frelis.SPO.Provider.PostgreSQL.Sql.PostgreSqlDialect.Instance;
    private static readonly SqlRenderer Renderer = new(Dialect, Frelis.SPO.Provider.PostgreSQL.Data.PostgreSqlValueConverter.ToStored);

    [Fact]
    public void HierarchyDelayedAndAliasStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("hierarchy-delayed-alias", HierarchyAliasDelayedGolden.Render(Renderer, Dialect, new Frelis.SPO.Provider.PostgreSQL.PostgreSqlProvider(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1"))));
}
