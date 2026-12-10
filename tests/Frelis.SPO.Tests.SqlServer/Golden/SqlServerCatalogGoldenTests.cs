using System.Data;
using Frelis.SPO.Provider.SqlServer.Schema;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer.Golden;

public sealed class SqlServerCatalogGoldenTests
{
    [Fact]
    public void CatalogStatementsUseOneTypedNameList()
    {
        var dialect = new SqlServerDialect("dbo");
        GoldenSql.VerifyText("catalog-name-reads", string.Join("\n",
            dialect.DescribeTables("@tables"), dialect.DescribeIndexes("@tables"), dialect.DescribeForeignKeys("@tables"),
            dialect.DescribeViews("@views"), SqlServerSchemaFingerprint.Sql(dialect)));
        Assert.Contains("SCHEMA_ID(@schema)", dialect.DescribeViews("@views", "@schema"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4_000, 4_000)]
    [InlineData(4_001, -1)]
    public void CatalogParameterKeepsTheEntireJsonArray(int length, int size)
    {
        var json = "[" + new string(' ', length - 2) + "]";
        var parameter = SqlServerCatalogNames.Bind("@tables", json);

        Assert.Equal("@tables", parameter.ParameterName);
        Assert.Equal(SqlDbType.NVarChar, parameter.SqlDbType);
        Assert.Equal(size, parameter.Size);
        Assert.Equal(json, parameter.Value);
    }
}
