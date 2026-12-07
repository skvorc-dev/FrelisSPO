using System.Net.Sockets;
using Npgsql;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>The PostgreSQL errors that are transient (card P1.F23.5); no server is needed.</summary>
public sealed class PostgreSqlTransientDialectTests
{
    private static readonly ISqlDialect Dialect = PostgreSqlDialect.Instance;

    [Theory]
    [InlineData("57P03", SpoTransientPhase.BeforeSend)] // cannot_connect_now
    [InlineData("53300", SpoTransientPhase.BeforeSend)] // too_many_connections
    [InlineData("08001", SpoTransientPhase.BeforeSend)] // sqlclient_unable_to_establish_sqlconnection
    [InlineData("08004", SpoTransientPhase.BeforeSend)] // sqlserver_rejected_establishment_of_sqlconnection
    [InlineData("08000", SpoTransientPhase.AfterSend)] // connection_exception
    [InlineData("08003", SpoTransientPhase.AfterSend)] // connection_does_not_exist
    [InlineData("08006", SpoTransientPhase.AfterSend)] // connection_failure
    [InlineData("08007", SpoTransientPhase.AfterSend)] // transaction_resolution_unknown
    [InlineData("57P01", SpoTransientPhase.AfterSend)] // admin_shutdown
    [InlineData("57P02", SpoTransientPhase.AfterSend)] // crash_shutdown
    public void AServerAnswerOfTheConnectionKindIsTheTypedTransientErrorWithItsPhase(string sqlState, SpoTransientPhase phase)
    {
        var server = new PostgresException("the server said secret-row", "FATAL", "FATAL", sqlState);

        var mapped = Assert.IsType<SpoTransientException>(Dialect.MapTransientError(server));

        Assert.Equal(phase, mapped.Phase);
        Assert.Same(server, mapped.InnerException);
        Assert.DoesNotContain("secret-row", mapped.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ADriverExceptionWithASocketCauseIsBeforeSendAndWithAnIoCauseAfterSend()
    {
        var refused = new NpgsqlException("x", new SocketException((int)SocketError.ConnectionRefused));
        var dropped = new NpgsqlException("x", new IOException("reset"));

        Assert.Equal(SpoTransientPhase.BeforeSend, Assert.IsType<SpoTransientException>(Dialect.MapTransientError(refused)).Phase);
        Assert.Equal(SpoTransientPhase.AfterSend, Assert.IsType<SpoTransientException>(Dialect.MapTransientError(dropped)).Phase);
    }

    [Theory]
    [InlineData("55P03")] // a lock timeout: its own type
    [InlineData("40P01")] // a deadlock
    [InlineData("40001")] // a serialization failure
    [InlineData("23505")] // a unique violation
    [InlineData("57014")] // a cancelled statement
    public void AnotherServerAnswerIsNotTransient(string sqlState) =>
        Assert.Null(Dialect.MapTransientError(new PostgresException("x", "ERROR", "ERROR", sqlState)));

    [Fact]
    public void ATimeoutAndAnyOtherExceptionAreNotTransient()
    {
        Assert.Null(Dialect.MapTransientError(new NpgsqlException("x", new TimeoutException())));
        Assert.Null(Dialect.MapTransientError(new NpgsqlException("x")));
        Assert.Null(Dialect.MapTransientError(new InvalidOperationException("x")));
    }
}
