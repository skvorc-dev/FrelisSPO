using Npgsql;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>The PostgreSQL error codes of lock errors as the typed errors (D-86, card P1.F7.5); no server is needed.</summary>
public sealed class PostgreSqlLockErrorMapTests
{
    private static readonly ISqlDialect Dialect = PostgreSqlDialect.Instance;

    [Theory]
    [InlineData("55P03", typeof(SpoLockTimeoutException))]
    [InlineData("40P01", typeof(SpoDeadlockException))]
    [InlineData("40001", typeof(SpoSerializationException))]
    public void ALockErrorOfTheServerIsMappedToItsTypedError(string sqlState, Type expected)
    {
        var server = new PostgresException("canceling statement: secret-row", "ERROR", "ERROR", sqlState);

        var mapped = Dialect.MapLockError(server);

        Assert.IsType(expected, mapped);
        Assert.IsAssignableFrom<SpoTransientLockException>(mapped);
        Assert.Same(server, mapped!.InnerException);
        Assert.DoesNotContain("secret-row", mapped.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("23505")] // a unique violation
    [InlineData("57014")] // a cancelled statement
    [InlineData("25P02")] // an aborted transaction
    public void AnotherErrorOfTheServerIsNotALockError(string sqlState)
    {
        Assert.Null(Dialect.MapLockError(new PostgresException("x", "ERROR", "ERROR", sqlState)));
        Assert.Null(Dialect.MapLockError(new InvalidOperationException("x")));
    }
}
