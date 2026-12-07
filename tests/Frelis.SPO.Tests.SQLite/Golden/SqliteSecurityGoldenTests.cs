using Frelis.SPO.Provider.SQLite.Sql;
using Frelis.SPO.Tests.Golden;
using Frelis.SPO.Tests.Security;
using Xunit;

namespace Frelis.SPO.Tests.SQLite.Golden;

/// <summary>The DDL of the security tables of <c>UseSecurity</c> (card P1.F14.1): the external-identity shape and the built-in shape, every table then its indexes, in model order.</summary>
public sealed class SqliteSecurityGoldenTests
{
    [Theory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public void TheSecuritySchemaMatchesTheGoldenFile(SecurityCase shape) =>
        GoldenSql.VerifyText(SecuritySchemaCases.GoldenName(shape), string.Join(";\n",
            SecuritySchemaCases.Tables(new Frelis.SPO.Provider.SQLite.SqliteProvider(), shape).SelectMany(table =>
                new[] { SqliteDialect.Instance.RenderCreateTable(table) }.Concat(SqliteDialect.Instance.RenderCreateIndexes(table)))));
}
