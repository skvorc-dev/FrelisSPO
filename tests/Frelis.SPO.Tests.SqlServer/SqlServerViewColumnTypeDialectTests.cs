using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.SqlServer.Schema;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>The kind comparison of a view column's type on SQL Server, without a server (card P1.F19.5b follow-up).</summary>
public sealed class SqlServerViewColumnTypeDialectTests
{
    private static readonly SqlServerDialect Dialect = new("dbo");

    [Theory]
    [InlineData("nvarchar", SpoStorageType.String)]
    [InlineData("varchar", SpoStorageType.String)]
    [InlineData("int", SpoStorageType.Int32)]
    [InlineData("bigint", SpoStorageType.Int32)] // COUNT_BIG widens an int
    [InlineData("int", SpoStorageType.Int64)]
    [InlineData("float", SpoStorageType.Double)]
    [InlineData("decimal", SpoStorageType.Decimal)]
    [InlineData("numeric", SpoStorageType.Decimal)]
    [InlineData("bit", SpoStorageType.Boolean)]
    [InlineData("datetime2", SpoStorageType.DateTime)]
    [InlineData("datetime2", SpoStorageType.DateTimeOffset)]
    [InlineData("uniqueidentifier", SpoStorageType.Guid)]
    [InlineData("varbinary", SpoStorageType.Binary)]
    [InlineData("date", SpoStorageType.DateOnly)]
    [InlineData("time", SpoStorageType.TimeOnly)]
    public void TheSameKindOfTypeMatches(string actual, SpoStorageType expected) =>
        Assert.True(SqlServerViewTypes.Matches(actual, Dialect.ColumnType(Column(expected))));

    [Theory]
    [InlineData("float", SpoStorageType.Int32)] // a sum of floats is no integer
    [InlineData("decimal", SpoStorageType.Int32)] // a fraction could hide
    [InlineData("decimal", SpoStorageType.Int64)]
    [InlineData("int", SpoStorageType.Double)]
    [InlineData("int", SpoStorageType.Decimal)]
    [InlineData("nvarchar", SpoStorageType.Int32)]
    [InlineData("int", SpoStorageType.String)]
    [InlineData("bit", SpoStorageType.Int32)]
    [InlineData("int", SpoStorageType.Boolean)]
    [InlineData("datetime", SpoStorageType.DateTime)] // the model's type is datetime2
    [InlineData("date", SpoStorageType.DateTime)]
    [InlineData("varbinary", SpoStorageType.Guid)]
    [InlineData("uniqueidentifier", SpoStorageType.String)]
    public void AnotherKindOfTypeIsADifference(string actual, SpoStorageType expected) =>
        Assert.False(SqlServerViewTypes.Matches(actual, Dialect.ColumnType(Column(expected))));

    private static SchemaColumn Column(SpoStorageType type) => new("C", type, false);
}
