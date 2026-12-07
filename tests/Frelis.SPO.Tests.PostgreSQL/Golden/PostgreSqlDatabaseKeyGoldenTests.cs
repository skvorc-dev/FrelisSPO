using Frelis.SPO.Provider.PostgreSQL.Sql;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL.Golden;

/// <summary>The DDL of keys PostgreSQL generates (card P1.F20.1), without and with the tenant column, compared with the committed files.</summary>
public sealed class PostgreSqlDatabaseKeyGoldenTests
{
    [Theory]
    [InlineData(false, "database-key-inserts")]
    [InlineData(true, "database-key-inserts-tenant")]
    public void TheInsertsReturnTheKeyAsInTheGoldenFile(bool tenantMode, string name) =>
        GoldenSql.VerifyText(name, DatabaseKeyGolden.Inserts(Frelis.SPO.Provider.PostgreSQL.Data.PostgreSqlSpoConnection.Renderer,
            new Frelis.SPO.Provider.PostgreSQL.PostgreSqlProvider(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1")), tenantMode));

    [Theory]
    [InlineData(false, "database-key-schema")]
    [InlineData(true, "database-key-schema-tenant")]
    public void TheCreatedSchemaMatchesTheGoldenFile(bool tenantMode, string name)
    {
        var dialect = PostgreSqlDialect.Instance;
        var provider = new Frelis.SPO.Provider.PostgreSQL.PostgreSqlProvider(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1"));
        var created = new HashSet<string>(dialect.NameComparer);
        var deferred = new List<string>();
        var statements = new List<string>();
        foreach (var table in DatabaseKeyGolden.Tables(provider, tenantMode))
        {
            statements.Add(dialect.RenderCreateTable(table, created, deferred));
            created.Add(table.Name);
        }
        GoldenSql.VerifyText(name, string.Join(";\n", statements.Concat(deferred)));
    }
}
