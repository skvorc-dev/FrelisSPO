using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

public sealed class SqlServerDialectAuditBoundaryTests
{
    [Theory]
    [InlineData(SpoComparisonOperator.GreaterThan, 0)]
    [InlineData(SpoComparisonOperator.GreaterThanOrEqual, 10)]
    [InlineData(SpoComparisonOperator.LessThan, 10)]
    [InlineData(SpoComparisonOperator.LessThanOrEqual, 0)]
    public void AuditBoundariesRenderWithExactMicrosecondParameters(SpoComparisonOperator operation, int expectedTicks)
    {
        var dialect = new SqlServerDialect("dbo");
        var renderer = new SqlRenderer(dialect, (column, value, tableName) => SqlServerValueConverter.ToStored(column, value, tableName));
        var table = AuditTables.AuditTable(null, new SpoStorageFormats(), dialect.MaxIdentifierLength, tenantMode: false, companyMode: true);
        var exact = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
        var predicate = AuditTables.OccurredAtBoundary(operation, exact.AddTicks(7));
        var statement = renderer.Count(new SpoQuery(table, predicate, [], null, null));
        Assert.Equal(operation, predicate.Operator);
        Assert.Equal(exact.AddTicks(expectedTicks), Assert.IsType<DateTime>(Assert.Single(statement.Parameters)));

        var max = DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);
        var end = AuditTables.OccurredAtBoundary(operation, max);
        var endStatement = renderer.Count(new SpoQuery(table, end, [], null, null));
        Assert.Equal(max.AddTicks(-9), Assert.IsType<DateTime>(Assert.Single(endStatement.Parameters)));
        Assert.Equal(operation switch
        {
            SpoComparisonOperator.GreaterThanOrEqual => SpoComparisonOperator.GreaterThan,
            SpoComparisonOperator.LessThan => SpoComparisonOperator.LessThanOrEqual,
            _ => operation,
        }, end.Operator);
    }
}
