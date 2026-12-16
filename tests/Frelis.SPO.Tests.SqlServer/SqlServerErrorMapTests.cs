using System.Globalization;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>
/// SQL Server and Azure SQL error mapping (D-62, D-86, D-120, card P1.F12.10): lock errors, constraints, truncation (8152/2628)
/// and transient cloud errors. Runs without a database server.
/// </summary>
public sealed class SqlServerErrorMapTests
{
    private static readonly SqlServerDialect Dialect = new("dbo");

    [Theory]
    [InlineData(1205, typeof(SpoDeadlockException), "SPO1114")]
    [InlineData(1222, typeof(SpoLockTimeoutException), "SPO1113")]
    [InlineData(3960, typeof(SpoSerializationException), "SPO1115")]
    [InlineData(3961, typeof(SpoSerializationException), "SPO1115")]
    public void LockErrorsMapToTypedLockExceptions(int number, Type expectedType, string expectedCode)
    {
        var inner = new InvalidOperationException("secret-row-lock");

        var mapped = SqlServerErrorMap.MapLockError(number, inner);

        var lockError = Assert.IsAssignableFrom<SpoTransientLockException>(mapped);
        Assert.IsType(expectedType, lockError);
        Assert.Equal(expectedCode, lockError.Code);
        Assert.Same(inner, lockError.InnerException);
        Assert.DoesNotContain("secret-row-lock", lockError.Message, StringComparison.Ordinal);
        Assert.Null(SqlServerErrorMap.MapTransientError(number, inner));
        Assert.False(SqlServerErrorMap.IsRowDataError(number));
    }

    [Theory]
    [InlineData(8152)]
    [InlineData(2628)]
    public void TruncationErrorsMapToSpoValueExceptionWithGenericMessageAndNeverTheValue(int number)
    {
        var inner = new InvalidOperationException("String or binary data would be truncated in table 'app.dbo.Item', column 'Code'. Truncated value: 'secret-value-123'.");

        var mapped = SqlServerErrorMap.MapValueError(number, inner, "Item");

        var valueError = Assert.IsType<SpoValueException>(mapped);
        Assert.Equal(SpoValueException.ValueTooLongCode, valueError.Code);
        Assert.Equal("SPO1261", valueError.Code);
        Assert.Equal("Item", valueError.Table);
        Assert.Equal(string.Empty, valueError.Column);
        Assert.Same(inner, valueError.InnerException);
        Assert.DoesNotContain("secret-value-123", valueError.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Truncated value", valueError.Message, StringComparison.Ordinal);
        Assert.True(SqlServerErrorMap.IsRowDataError(number));
        Assert.Null(SqlServerErrorMap.MapLockError(number, inner));
        Assert.Null(SqlServerErrorMap.MapConstraintViolation(number, inner.Message, inner, "Item", "Item", ["Id"]));
        Assert.Null(SqlServerErrorMap.MapTransientError(number, inner));
    }

    [Theory]
    [InlineData(8115)]
    [InlineData(241)]
    [InlineData(242)]
    public void RangeErrorsAreSpo1262WithoutTheServersText(int number)
    {
        const string sentinel = "sentinel-range-input";
        var server = new InvalidOperationException(sentinel);

        var mapped = Assert.IsType<SpoValueException>(SqlServerErrorMap.MapValueError(number, server, "Item"));

        Assert.Equal(("SPO1262", "Item", ""), (mapped.Code, mapped.Table, mapped.Column));
        Assert.Same(server, mapped.InnerException);
        Assert.DoesNotContain(sentinel, mapped.Message, StringComparison.Ordinal);
        Assert.True(SqlServerErrorMap.IsRowDataError(number));
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(-1)]
    [InlineData(20)]
    [InlineData(64)]
    [InlineData(233)]
    [InlineData(997)]
    [InlineData(1204)]
    [InlineData(4060)]
    [InlineData(4221)]
    [InlineData(10053)]
    [InlineData(10054)]
    [InlineData(10060)]
    [InlineData(10061)]
    [InlineData(10928)]
    [InlineData(10929)]
    [InlineData(10936)]
    [InlineData(11001)]
    [InlineData(40143)]
    [InlineData(40197)]
    [InlineData(40501)]
    [InlineData(40540)]
    [InlineData(40544)]
    [InlineData(40549)]
    [InlineData(40550)]
    [InlineData(40551)]
    [InlineData(40552)]
    [InlineData(40553)]
    [InlineData(40613)]
    [InlineData(40615)]
    [InlineData(40627)]
    [InlineData(42108)]
    [InlineData(42109)]
    [InlineData(49918)]
    [InlineData(49919)]
    [InlineData(49920)]
    public void TransientCloudAndConnectionErrorsMapToSpoTransientExceptionWithoutDriverText(int number)
    {
        var inner = new InvalidOperationException("Resource limit secret-server-name reached.");

        var mapped = SqlServerErrorMap.MapTransientError(number, inner);

        var transient = Assert.IsType<SpoTransientException>(mapped);
        Assert.Equal(SpoTransientException.ErrorCode, transient.Code);
        Assert.Equal("SPO1260", transient.Code);
        Assert.Same(inner, transient.InnerException);
        Assert.DoesNotContain("secret-server-name", transient.Message, StringComparison.Ordinal);
        Assert.False(SqlServerErrorMap.IsRowDataError(number));
        Assert.Null(SqlServerErrorMap.MapLockError(number, inner));
        Assert.Null(SqlServerErrorMap.MapValueError(number, inner, "Item"));
    }

    [Theory]
    [InlineData(208)]  // invalid object name
    [InlineData(515)]  // cannot insert null
    [InlineData(547)]  // FK / check constraint
    [InlineData(2601)] // duplicate key row in unique index
    [InlineData(2627)] // PK / unique constraint violation
    [InlineData(2628)] // truncation
    [InlineData(8115)] // arithmetic overflow
    [InlineData(8152)] // truncation
    public void NonTransientOrApplicationErrorsDoNotMapToSpoTransientException(int number)
    {
        Assert.Null(SqlServerErrorMap.MapTransientError(number, new InvalidOperationException("x")));
    }

    [Fact]
    public void DialectMethodsReturnNullOrFalseForNonSqlExceptions()
    {
        var other = new InvalidOperationException("not a SqlException");
        Assert.Null(Dialect.MapLockError(other));
        Assert.Null(Dialect.MapConstraintViolation(other));
        Assert.Null(Dialect.MapValueError(other, "Item"));
        Assert.Null(Dialect.MapTransientError(other));
        Assert.False(Dialect.IsRowDataError(other));
    }

    [Theory]
    [InlineData("en", "A value is longer than its column in the database allows (SPO1261).")]
    [InlineData("de", "Ein Wert ist länger, als es seine Spalte in der Datenbank zulässt (SPO1261).")]
    [InlineData("es", "Un valor es más largo de lo que permite su columna en la base de datos (SPO1261).")]
    [InlineData("hr", "Vrijednost je dulja nego što njezin stupac u bazi podataka dopušta (SPO1261).")]
    public void ValueTooLongMessageIsTranslated(string culture, string expectedPrefix)
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        try
        {
            var ex = Assert.IsType<SpoValueException>(SqlServerErrorMap.MapValueError(2628, new InvalidOperationException("secret"), "Item"));
            Assert.StartsWith(expectedPrefix, ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
