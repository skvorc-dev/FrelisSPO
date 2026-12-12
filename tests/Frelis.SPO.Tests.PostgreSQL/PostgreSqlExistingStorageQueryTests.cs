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

    [Fact]
    public void AnInListWithValuesOutsideThePhysicalRangeIsOneBigintArraySoNoneMatchesAndNoneFails()
    {
        var renderer = new SqlRenderer(PostgreSqlDialect.Instance, PostgreSqlValueConverter.ToStored);
        var statement = renderer.Select(new SpoQuery(Table, new SpoKeyInPredicate(["Quantity"], [[40000], [5], [-40000]]), [], null, null, ["Id"]));

        var parameter = Assert.IsType<PostgreSqlExistingParameter>(Assert.Single(statement.Parameters));
        Assert.True(parameter.IsList);
        Assert.Equal([40000L, 5L, -40000L], Assert.IsType<long[]>(parameter.Value));
        Assert.Contains("= ANY(@p0)", statement.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ABulkFilterWithAnInListOnANarrowColumnDoesNotFailOnAnOutOfRangeValue()
    {
        var renderer = new SqlRenderer(PostgreSqlDialect.Instance, PostgreSqlValueConverter.ToStored);
        var where = new SpoKeyInPredicate(["Quantity"], [[40000], [3]]);
        var delete = Assert.Single(renderer.Bulk(new BulkCommand(Table, where, null, [])));

        Assert.Single(delete.Parameters);
    }
}
