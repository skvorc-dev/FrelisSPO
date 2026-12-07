using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>The test helper that builds a server error works with the driver in use, and the dialect reads the number from it (no server).</summary>
public sealed class SqlServerTestErrorsTests
{
    [Theory]
    [InlineData(2627)]
    [InlineData(1222)]
    public void ABuiltErrorCarriesItsNumber(int number)
    {
        var error = SqlServerTestErrors.Create(number);

        Assert.Equal(number, error.Number);
        Assert.Equal(number, error.Errors[0].Number);
    }

    [Fact]
    public void ABuiltLockTimeoutIsMappedToItsTypedError()
    {
        var mapped = new SqlServerDialect("dbo").MapLockError(SqlServerTestErrors.Create(1222));

        Assert.IsType<SpoLockTimeoutException>(mapped);
    }
}
