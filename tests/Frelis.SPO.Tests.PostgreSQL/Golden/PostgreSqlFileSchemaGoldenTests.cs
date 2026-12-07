using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Npgsql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

public sealed class PostgreSqlFileSchemaGoldenTests
{
    [Fact]
    public void TheTenantFileSchemaMatchesTheGoldenFile()
    {
        // The schema is rendered, not sent: nothing connects.
        using var source = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1");
        var dialect = PostgreSqlDialect.Instance;
        var created = new HashSet<string>(dialect.NameComparer);
        var deferred = new List<string>();
        var statements = FileSchemaGolden.TenantTables(new PostgreSqlProvider(source))
            .Select(table => dialect.RenderCreateTable(table, created, deferred)).ToList();

        GoldenSql.VerifyText(FileSchemaGolden.TenantCase, string.Join(";\n", statements.Concat(deferred)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheCompanyFileSchemaMatchesTheGoldenFile(bool tenantMode)
    {
        // The schema is rendered, not sent: nothing connects.
        using var source = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1");
        var dialect = PostgreSqlDialect.Instance;
        var created = new HashSet<string>(dialect.NameComparer);
        var deferred = new List<string>();
        var statements = FileSchemaGolden.CompanyTables(new PostgreSqlProvider(source), tenantMode)
            .Select(table => dialect.RenderCreateTable(table, created, deferred)).ToList();

        GoldenSql.VerifyText(FileSchemaGolden.CompanyCase(tenantMode), string.Join(";\n", statements.Concat(deferred)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheFileSchemaMatchesTheGoldenFile(bool switchesOn)
    {
        // The schema is rendered, not sent: nothing connects.
        using var source = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1");
        var dialect = PostgreSqlDialect.Instance;
        var created = new HashSet<string>(dialect.NameComparer);
        var deferred = new List<string>();
        var statements = FileSchemaGolden.Tables(new PostgreSqlProvider(source), switchesOn)
            .Select(table => dialect.RenderCreateTable(table, created, deferred)).ToList();

        GoldenSql.VerifyText(FileSchemaGolden.Case(switchesOn), string.Join(";\n", statements.Concat(deferred)));
    }
}
