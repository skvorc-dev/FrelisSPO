using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.Golden;
using Frelis.SPO.Tests.Security;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer.Golden;

/// <summary>The DDL of the security tables of <c>UseSecurity</c> (card P1.F14.1): the external-identity shape and the built-in shape. Renders offline; no server is needed.</summary>
public sealed class SqlServerSecurityGoldenTests
{
    [Theory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public void TheSecuritySchemaMatchesTheGoldenFile(SecurityCase shape)
    {
        var dialect = new SqlServerDialect("dbo");
        var created = new HashSet<string>(StringComparer.Ordinal);
        var deferred = new List<string>();
        var statements = new List<string>();
        foreach (var table in SecuritySchemaCases.Tables(new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), shape))
        {
            statements.Add(dialect.RenderCreateTable(table, created, deferred));
            created.Add(table.Name);
        }
        GoldenSql.VerifyText(SecuritySchemaCases.GoldenName(shape), string.Join(";\n", statements.Concat(deferred)));
    }
}
