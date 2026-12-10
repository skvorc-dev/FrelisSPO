using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer.Golden;

public sealed class SqlServerColumnDefaultGoldenTests
{
    [Fact]
    public void FreshAndMigratedColumnDefaults()
    {
        var provider = new SqlServerProvider("Server=localhost,1;Database=offline");
        var dialect = new SqlServerDialect("dbo");
        GoldenSql.VerifyText("column-defaults", DeclaredDefaultModule.RenderGolden(provider, dialect.RenderCreateTable));
        var catalogSql = dialect.DescribeTablesWithDefaults("@tables");
        Assert.Contains(SqlServerCatalogNames.Read("@tables"), catalogSql, StringComparison.Ordinal);
        Assert.Contains("OBJECT_DEFINITION(c.default_object_id)", catalogSql, StringComparison.Ordinal);
    }
}
