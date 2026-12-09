using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F5e.2b on PostgreSQL.</summary>
public sealed class PostgreSqlAliasValueGoldenTests
{
    private static readonly ISqlDialect Dialect = Frelis.SPO.Provider.PostgreSQL.Sql.PostgreSqlDialect.Instance;
    private static readonly SqlRenderer Renderer = new(Dialect, Frelis.SPO.Provider.PostgreSQL.Data.PostgreSqlValueConverter.ToStored);

    [Fact]
    public void ValueAliasStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("alias-values", AliasValueGolden.Render(Renderer, Dialect,
            new Frelis.SPO.Provider.PostgreSQL.PostgreSqlProvider(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1"))));

    [Fact]
    public void WiderScalarAliasStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("alias-wider-scalars", AliasValueGolden.RenderWider(Renderer, Dialect,
            new Frelis.SPO.Provider.PostgreSQL.PostgreSqlProvider(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1"))));

    [Fact]
    public void ChildAliasStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("alias-child-collections", AliasValueGolden.RenderChildren(Renderer, Dialect,
            new Frelis.SPO.Provider.PostgreSQL.PostgreSqlProvider(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1"))));
}
