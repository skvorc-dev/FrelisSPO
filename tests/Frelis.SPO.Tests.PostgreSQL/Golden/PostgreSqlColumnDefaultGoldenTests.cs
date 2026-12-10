using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Npgsql;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL.Golden;

public sealed class PostgreSqlColumnDefaultGoldenTests
{
    [Fact]
    public void FreshAndMigratedColumnDefaults()
    {
        using var source = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1");
        var provider = new PostgreSqlProvider(source);
        var dialect = PostgreSqlDialect.Instance;
        GoldenSql.VerifyText("column-defaults", DeclaredDefaultModule.RenderGolden(provider, dialect.RenderCreateTable));
    }
}
