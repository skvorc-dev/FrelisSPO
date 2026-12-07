using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>
/// The lock tests of sequential numbers on PostgreSQL (card P1.F8.5), and the first use of a series under a snapshot: the saver
/// whose snapshot is older than the other saver's counter gets the typed serialization error, and a retry resolves it.
/// </summary>
public sealed class PostgreSqlSequentialRaceTests(PostgreSqlFixture fixture) : SequentialLockTests(fixture), IClassFixture<PostgreSqlFixture>
{
    // The right block takes its snapshot, then the left saver starts the series and commits, then the right block saves into the
    // same new series: its statement meets a counter row its snapshot cannot see.
    private async Task<(Exception? Error, List<int> Attempts)> RunFirstUseUnderASnapshot(SpoIsolationLevel isolation, int retries)
    {
        Open(Model).Dispose();
        await using var left = Open(Model);
        await using var right = Open(Model);
        var snapshotTaken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var leftSaved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = new List<int>();

        var running = Task.Run(() => Record.ExceptionAsync(() => right.ExecuteInTransactionAsync(async scope =>
        {
            attempts.Add(scope.Attempt);
            // The first read fixes the block's snapshot.
            Assert.Null(await right.GetObjectByKeyAsync<SaInvoice>(Guid.NewGuid()));
            if (scope.Attempt == 1)
            {
                snapshotTaken.TrySetResult();
                await leftSaved.Task.WaitAsync(Limit);
            }
            Invoice(right);
            await right.CommitChangesAsync();
        }, new SpoTransactionOptions { Isolation = isolation, Retries = retries })));

        await Task.WhenAny(snapshotTaken.Task, running);
        Assert.True(snapshotTaken.Task.IsCompletedSuccessfully);
        Invoice(left);
        await left.CommitChangesAsync();
        leftSaved.SetResult();
        return (await running.WaitAsync(Limit), attempts);
    }

    [ConformanceTheory]
    [InlineData(SpoIsolationLevel.RepeatableRead)]
    [InlineData(SpoIsolationLevel.Serializable)]
    public async Task UnderASnapshotTheSecondSaverOfANewSeriesGetsTheTypedSerializationError(SpoIsolationLevel isolation)
    {
        var (error, attempts) = await RunFirstUseUnderASnapshot(isolation, retries: 0);

        var serialization = Assert.IsType<SpoSerializationException>(error);
        Assert.Equal("SPO1115", serialization.Code);
        Assert.Equal([1], attempts);
        Assert.Equal([1L], Numbers());
    }

    [ConformanceTheory]
    [InlineData(SpoIsolationLevel.RepeatableRead)]
    [InlineData(SpoIsolationLevel.Serializable)]
    public async Task ARetryResolvesTheSerializationErrorOfTheFirstUse(SpoIsolationLevel isolation)
    {
        var (error, attempts) = await RunFirstUseUnderASnapshot(isolation, retries: 2);

        Assert.Null(error);
        Assert.Equal([1, 2], attempts);
        Assert.Equal([1L, 2L], Numbers());
    }
}
