using Npgsql;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Provider.PostgreSQL.Data;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>The isolation level of a transaction block on a real PostgreSQL (D-86, card P1.F7.1b): what the block asks for is in force, read back from the server.</summary>
public sealed class PostgreSqlIsolationTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    private ISpoObjectSpace Open() => new SpoModelBuilder().AddModule<TransactionModule>().Build(NewProvider()).OpenObjectSpace(Db);

    // The level of the transaction the ObjectSpace is in right now, asked of the server on the ObjectSpace's own connection.
    private static string LevelInForce(ISpoObjectSpace space)
    {
        var connection = (PostgreSqlSpoConnection)((SpoObjectSpace)space).RowConnection!; // Safe: the PostgreSQL connection has the typed row path.
        var transaction = connection.CurrentInner!; // Safe: read inside a block, where a transaction is open.
        using var command = new NpgsqlCommand("SHOW transaction_isolation", transaction.Connection, transaction);
        return (string)command.ExecuteScalar()!; // Safe: SHOW always returns one text value.
    }

    [ConformanceTheory]
    [InlineData(SpoIsolationLevel.ReadCommitted, "read committed")]
    [InlineData(SpoIsolationLevel.RepeatableRead, "repeatable read")]
    [InlineData(SpoIsolationLevel.Serializable, "serializable")]
    public async Task TheLevelABlockAsksForIsInForceInsideIt(SpoIsolationLevel level, string expected)
    {
        await using var space = Open();
        string? sync = null, async = null, nested = null;

        space.ExecuteInTransaction(scope =>
        {
            Assert.Equal(level, scope.Isolation);
            sync = LevelInForce(space);
            space.ExecuteInTransaction(_ => nested = LevelInForce(space));
        }, new SpoTransactionOptions { Isolation = level });
        await space.ExecuteInTransactionAsync(_ =>
        {
            async = LevelInForce(space);
            return Task.CompletedTask;
        }, new SpoTransactionOptions { Isolation = level });

        Assert.Equal(expected, sync);
        Assert.Equal(expected, nested);
        Assert.Equal(expected, async);
    }

    [ConformanceFact]
    public void ABlockWithoutALevelRunsAtTheServersDefaultAndALevelDoesNotOutliveItsBlock()
    {
        using var space = Open();
        var standard = (string)Db.Scalar("SHOW default_transaction_isolation")!; // Safe: SHOW always returns one text value.
        string? serializable = null, after = null;
        SpoIsolationLevel? reported = SpoIsolationLevel.Serializable;

        space.ExecuteInTransaction(_ => serializable = LevelInForce(space), new SpoTransactionOptions { Isolation = SpoIsolationLevel.Serializable });
        space.ExecuteInTransaction(scope =>
        {
            reported = scope.Isolation;
            after = LevelInForce(space);
        });

        Assert.Equal("serializable", serializable);
        Assert.Equal(standard, after);
        Assert.Null(reported); // the server's default is not asked, so the scope does not name a level
    }

    [ConformanceFact]
    public async Task TheProviderBeginsATransactionAtEachLevel()
    {
        await using var connection = OpenConnection();
        foreach (var (level, expected) in new[]
        {
            (SpoIsolationLevel.ReadCommitted, "read committed"), (SpoIsolationLevel.RepeatableRead, "repeatable read"), (SpoIsolationLevel.Serializable, "serializable"),
        })
        {
            await using var transaction = await connection.BeginTransactionAsync(new SpoTransactionStart(TimeSpan.FromSeconds(10), level), CancellationToken.None);
            Assert.Equal(level, transaction.Isolation);
            var inner = ((PostgreSqlSpoTransaction)transaction).Inner;
            await using var command = new NpgsqlCommand("SHOW transaction_isolation", inner.Connection, inner);
            Assert.Equal(expected, await command.ExecuteScalarAsync());
            await transaction.RollbackAsync(CancellationToken.None);
        }
    }
}
