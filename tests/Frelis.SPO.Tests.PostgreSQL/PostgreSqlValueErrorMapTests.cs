using Npgsql;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>PostgreSQL write error mapping for truncation and numeric or date range failures, without a live server.</summary>
public sealed class PostgreSqlValueErrorMapTests
{
    private static readonly ISqlDialect Dialect = PostgreSqlDialect.Instance;

    [Fact]
    public void ATooLongValueIsSpo1261WithoutTheServersText()
    {
        var server = new PostgresException("value too long: secret-row", "ERROR", "ERROR", "22001");

        var mapped = Assert.IsType<SpoValueException>(Dialect.MapValueError(server, "Person"));

        Assert.Equal(SpoValueException.ValueTooLongCode, mapped.Code);
        Assert.Equal("Person", mapped.Table);
        Assert.Same(server, mapped.InnerException);
        Assert.DoesNotContain("secret-row", mapped.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("22003")]
    [InlineData("22007")]
    [InlineData("22008")]
    public void AProviderRangeErrorIsSpo1262WithoutTheServersText(string sqlState)
    {
        const string sentinel = "sentinel-range-input";
        var server = new PostgresException(sentinel, "ERROR", "ERROR", sqlState);

        var mapped = Assert.IsType<SpoValueException>(Dialect.MapValueError(server, "Person"));

        Assert.Equal(("SPO1262", "Person", ""), (mapped.Code, mapped.Table, mapped.Column));
        Assert.Same(server, mapped.InnerException);
        Assert.DoesNotContain(sentinel, mapped.Message, StringComparison.Ordinal);
        Assert.True(Dialect.IsRowDataError(server));
    }

    [Theory]
    [InlineData("22012")] // division by zero remains a different error
    [InlineData("23505")] // a unique violation
    public void AnotherErrorOfTheServerIsNotAValueError(string sqlState)
    {
        Assert.Null(Dialect.MapValueError(new PostgresException("x", "ERROR", "ERROR", sqlState)));
        Assert.Null(Dialect.MapValueError(new InvalidOperationException("x")));
    }
}
