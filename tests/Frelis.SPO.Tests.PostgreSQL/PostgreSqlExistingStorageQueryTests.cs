using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Data;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>Constants of a query against a mapped column keep their logical value; only a write is checked against the physical range (P1.CR.1b).</summary>
public sealed class PostgreSqlExistingStorageQueryTests
{
    private static readonly SchemaTable Table = new("Stock",
    [
        new("Id", SpoStorageType.Int32, false),
        new("Quantity", SpoStorageType.Int32, false) { ExistingStorage = new(ExistingColumnKind.Int16) },
    ], ["Id"]);

    [Theory]
    [InlineData(30000, (int)ExistingColumnKind.Int16)]
    [InlineData(40000, (int)ExistingColumnKind.Int32)]
    [InlineData(-40000, (int)ExistingColumnKind.Int32)]
    public void AComparisonConstantOutsideThePhysicalRangeIsNotARangeError(int value, int parameterKind)
    {
        var renderer = new SqlRenderer(PostgreSqlDialect.Instance, PostgreSqlValueConverter.ToStored);
        var statement = renderer.Select(new SpoQuery(Table, new SpoComparisonPredicate("Quantity", SpoComparisonOperator.LessThan, value), [], null, null, ["Id"]));

        var parameter = Assert.IsType<PostgreSqlExistingParameter>(Assert.Single(statement.Parameters));
        Assert.Equal((ExistingColumnKind)parameterKind, parameter.Storage.Kind);
        Assert.Equal(value, Convert.ToInt32(parameter.Value));
    }
}
