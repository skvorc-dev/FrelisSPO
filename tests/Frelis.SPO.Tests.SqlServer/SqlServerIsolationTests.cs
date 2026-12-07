using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>
/// The isolation level of a transaction block on a real SQL Server (D-86, card P1.F7.1b): what the block asks for is in force, read
/// back from the server, and the session is back at read committed when the block has ended.
/// </summary>
/// <remarks><c>sys.dm_exec_sessions.transaction_isolation_level</c>: 2 is read committed, 4 serializable, 5 snapshot.</remarks>
public sealed class SqlServerIsolationTests(SqlServerFixture fixture) : ConformanceTests(fixture), IClassFixture<SqlServerFixture>
{
    private const int ReadCommitted = 2;
    private const int Serializable = 4;
    private const int Snapshot = 5;
    private const string LevelOfThisSession = "SELECT CAST(transaction_isolation_level AS int) FROM sys.dm_exec_sessions WHERE session_id = @@SPID";

    private ISpoObjectSpace Open() => new SpoModelBuilder().AddModule<TransactionModule>().Build(NewProvider()).OpenObjectSpace(Db);

    private static SqlServerSpoConnection ConnectionOf(ISpoObjectSpace space) =>
        (SqlServerSpoConnection)((SpoObjectSpace)space).RowConnection!; // Safe: the SQL Server connection has the typed row path.

    // The level of the ObjectSpace's own session, inside its open transaction when it has one.
    private static int LevelInForce(SqlServerSpoConnection connection)
    {
        using var command = new SqlCommand(LevelOfThisSession, connection.Connection, connection.CurrentInner);
        return (int)command.ExecuteScalar();
    }

    [ConformanceTheory]
    [InlineData(SpoIsolationLevel.ReadCommitted, ReadCommitted)]
    [InlineData(SpoIsolationLevel.RepeatableRead, Snapshot)] // one snapshot for the block, readers do not block writers
    [InlineData(SpoIsolationLevel.Serializable, Serializable)]
    public async Task TheLevelABlockAsksForIsInForceInsideItAndTheSessionIsReadCommittedAgainBehindIt(SpoIsolationLevel level, int expected)
    {
        await using var space = Open();
        var connection = ConnectionOf(space);
        int sync = 0, nested = 0, async = 0;

        space.ExecuteInTransaction(scope =>
        {
            Assert.Equal(level, scope.Isolation);
            sync = LevelInForce(connection);
            space.ExecuteInTransaction(_ => nested = LevelInForce(connection));
        }, new SpoTransactionOptions { Isolation = level });
        var afterCommit = LevelInForce(connection);

        await Assert.ThrowsAsync<InvalidOperationException>(() => space.ExecuteInTransactionAsync(_ =>
        {
            async = LevelInForce(connection);
            throw new InvalidOperationException("stop");
        }, new SpoTransactionOptions { Isolation = level }));
        var afterRollback = LevelInForce(connection);

        Assert.Equal(expected, sync);
        Assert.Equal(expected, nested);
        Assert.Equal(expected, async);
        // SQL Server keeps a transaction's level for the session; the provider sets it back, so later reads are not run at it.
        Assert.Equal(ReadCommitted, afterCommit);
        Assert.Equal(ReadCommitted, afterRollback);
    }

    [ConformanceFact]
    public void ABlockWithoutALevelIsReadCommitted()
    {
        using var space = Open();
        var connection = ConnectionOf(space);
        var level = 0;
        SpoIsolationLevel? reported = null;

        space.ExecuteInTransaction(scope =>
        {
            reported = scope.Isolation;
            level = LevelInForce(connection);
        });

        Assert.Equal(ReadCommitted, level);
        Assert.Equal(SpoIsolationLevel.ReadCommitted, reported);
    }

    [ConformanceFact]
    public async Task TheProviderBeginsATransactionAtEachLevelAndSetsTheSessionBackWhenItIsDisposed()
    {
        await using var opened = OpenConnection();
        var connection = (SqlServerSpoConnection)opened;
        foreach (var (level, expected) in new[]
        {
            (SpoIsolationLevel.ReadCommitted, ReadCommitted), (SpoIsolationLevel.RepeatableRead, Snapshot), (SpoIsolationLevel.Serializable, Serializable),
        })
        {
            await using (var transaction = await opened.BeginTransactionAsync(new SpoTransactionStart(TimeSpan.FromSeconds(10), level), CancellationToken.None))
            {
                Assert.Equal(level, transaction.Isolation);
                Assert.Equal(expected, LevelInForce(connection));
            } // disposed without a commit: rolled back

            Assert.Equal(ReadCommitted, LevelInForce(connection));
        }
    }
}
