using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>The SQL Server error numbers of lock and snapshot errors as the typed errors (D-86, card P1.F12.9); no server is needed.</summary>
public sealed class SqlServerLockErrorMapTests
{
    [Theory]
    [InlineData(1222, typeof(SpoLockTimeoutException))]
    [InlineData(1205, typeof(SpoDeadlockException))]
    [InlineData(3960, typeof(SpoSerializationException))]
    [InlineData(3961, typeof(SpoSerializationException))]
    public void ALockErrorOfTheServerIsMappedToItsTypedError(int number, Type expected)
    {
        var server = new InvalidOperationException("Lock request time out: secret-row");

        var mapped = SqlServerDialect.MapLockError(number, server);

        Assert.IsType(expected, mapped);
        Assert.IsAssignableFrom<SpoTransientLockException>(mapped);
        Assert.Same(server, mapped!.InnerException);
        Assert.DoesNotContain("secret-row", mapped.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2627)] // primary key / unique constraint
    [InlineData(2601)] // unique index
    [InlineData(547)]  // foreign key / check constraint
    [InlineData(8115)] // arithmetic overflow
    public void AnotherErrorOfTheServerIsNotALockError(int number)
    {
        Assert.Null(SqlServerDialect.MapLockError(number, new InvalidOperationException("x")));
        Assert.Null(new SqlServerDialect("dbo").MapLockError(new InvalidOperationException("x")));
    }
}
