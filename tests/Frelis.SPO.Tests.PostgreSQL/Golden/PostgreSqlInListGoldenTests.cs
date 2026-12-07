using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F5e.10 on PostgreSQL: a list of one column is one array parameter, so it has no length limit of its own.</summary>
public sealed class PostgreSqlInListGoldenTests
{
    private static readonly ISqlDialect Dialect = Frelis.SPO.Provider.PostgreSQL.Sql.PostgreSqlDialect.Instance;
    private static readonly SqlRenderer Renderer = new(Dialect, Frelis.SPO.Provider.PostgreSQL.Data.PostgreSqlValueConverter.ToStored);
    private static readonly Frelis.SPO.Provider.PostgreSQL.PostgreSqlProvider Provider = new(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1"));

    [Fact]
    public void InListStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("in-lists", InListGolden.Render(Renderer, Dialect, Provider));

    [Fact]
    public void AListBeyondTheParameterCountOfOtherProvidersIsStillOneStatementWithOneArray()
    {
        var text = InListGolden.Long(Renderer, Dialect, Provider, Frelis.SPO.Provider.PostgreSQL.Sql.PostgreSqlDialect.ParameterLimit * 2);
        Assert.Contains("ANY(", text, StringComparison.Ordinal);
    }
}
