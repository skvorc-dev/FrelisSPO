using Frelis.SPO.Tests.Golden;
using Frelis.SPO.Tests.Security;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL.Golden;

/// <summary>The DDL of the security tables of <c>UseSecurity</c> (card P1.F14.1): the external-identity shape and the built-in shape. Renders offline; no server is needed.</summary>
public sealed class PostgreSqlSecurityGoldenTests
{
    [Theory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public void TheSecuritySchemaMatchesTheGoldenFile(SecurityCase shape)
    {
        var dialect = Frelis.SPO.Provider.PostgreSQL.Sql.PostgreSqlDialect.Instance;
        var created = new HashSet<string>(dialect.NameComparer);
        var deferred = new List<string>();
        var statements = new List<string>();
        foreach (var table in SecuritySchemaCases.Tables(new Frelis.SPO.Provider.PostgreSQL.PostgreSqlProvider(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1")), shape))
        {
            statements.Add(dialect.RenderCreateTable(table, created, deferred));
            created.Add(table.Name);
        }
        GoldenSql.VerifyText(SecuritySchemaCases.GoldenName(shape), string.Join(";\n", statements.Concat(deferred)));
    }
}
