using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>The phase of a SQL Server transient error (cards P1.F23.5 and P1.F12.16); no server is needed.</summary>
public sealed class SqlServerTransientDialectTests
{
    private static readonly ISqlDialect Dialect = new SqlServerDialect("dbo");

    [Theory]
    [InlineData(4060, SpoTransientPhase.BeforeSend)] // cannot open the database of the login
    [InlineData(10061, SpoTransientPhase.BeforeSend)] // connection refused
    [InlineData(11001, SpoTransientPhase.BeforeSend)] // host not found
    [InlineData(40613, SpoTransientPhase.BeforeSend)] // database not available
    [InlineData(40615, SpoTransientPhase.BeforeSend)] // refused by the firewall
    [InlineData(-2, SpoTransientPhase.AfterSend)] // timeout
    [InlineData(10053, SpoTransientPhase.AfterSend)] // connection aborted
    [InlineData(596, SpoTransientPhase.AfterSend)] // the server ended the session during the statement
    [InlineData(10054, SpoTransientPhase.AfterSend)] // connection reset
    [InlineData(10060, SpoTransientPhase.AfterSend)] // network timeout, at connect or later
    [InlineData(40197, SpoTransientPhase.AfterSend)] // error while processing the request
    [InlineData(40501, SpoTransientPhase.AfterSend)] // service busy
    public void ATransientErrorSaysWhetherItArrivedBeforeAnythingWasSent(int number, SpoTransientPhase phase)
    {
        var server = SqlServerTestErrors.Create(number);

        var mapped = Assert.IsType<SpoTransientException>(Dialect.MapTransientError(server));

        Assert.Equal(phase, mapped.Phase);
        Assert.Same(server, mapped.InnerException);
    }

    [Theory]
    [InlineData("Transport error (provider: TCP Provider, error: 2 - Connection was terminated)")]
    [InlineData("Transport error (provider: TCP Provider, error: 0 - Success)")] // the server ended the session
    public void AManagedTcpConnectionTerminationHasAnUncertainSendPhase(string terminated)
    {
        var server = SqlServerTestErrors.Create(0, 20, terminated);
        Assert.Equal(terminated, server.Errors[0].Message);

        var mapped = Assert.IsType<SpoTransientException>(Dialect.MapTransientError(server));

        Assert.Equal(SpoTransientPhase.AfterSend, mapped.Phase);
        Assert.Same(server, mapped.InnerException);
        Assert.Null(Dialect.MapTransientError(SqlServerTestErrors.Create(0, 16, terminated)));
        Assert.Null(Dialect.MapTransientError(SqlServerTestErrors.Create(0, 20, "Unrelated driver error")));
        Assert.Null(Dialect.MapTransientError(SqlServerTestErrors.Create(0, 20, "TCP Provider, error: 40 - Failed. Detail: 2 - Other.")));
    }

    [Fact]
    public void OneNumberThatMayHaveArrivedLaterMakesTheWholeAnswerAfterSend()
    {
        var inner = new InvalidOperationException("x");

        Assert.Equal(SpoTransientPhase.AfterSend, SqlServerErrorMap.MapTransientError([4060, 10054], inner)!.Phase);
        // A number that is not retryable says nothing about the phase.
        Assert.Equal(SpoTransientPhase.BeforeSend, SqlServerErrorMap.MapTransientError([4060, 18456], inner)!.Phase);
        Assert.Null(SqlServerErrorMap.MapTransientError([18456], inner));
    }
}
