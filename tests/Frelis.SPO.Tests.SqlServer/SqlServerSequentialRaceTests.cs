using System.Globalization;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>
/// A document with one sequential number per device and nothing else sequential: two savers in different series share no counter.
/// <c>SaInvoice</c> cannot show that, because its ticket is one series for the whole class and its slip one per kind, so two savers
/// of any two invoices share those counters and the second waits for the first by design.
/// </summary>
[SpoEntity("9f4b5c63-4d5e-4f70-b182-8c9d0e1f2a77")]
public partial class SqRaceDoc : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string DeviceCode { get => field; set => SetPropertyValue(nameof(DeviceCode), ref field, value); } = "";
    [SpoField(2), SpoSequential(SeriesBy = new[] { nameof(DeviceCode) })] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

public sealed class SqRaceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SqRaceDoc.SpoMetadata];
}

/// <summary>
/// Sequential counter concurrency tests specific to SQL Server (D-87, D-155 (3), card P1.F12.11): under <c>RepeatableRead</c>
/// (<c>SNAPSHOT</c>), an <c>UPDLOCK</c> on a counter updated after the snapshot started raises error 3960 (<c>SPO1115</c>) and a
/// retry resolves it without a gap; under <c>ReadCommitted</c>, neighbouring new series held open concurrently do not range-lock or
/// deadlock because the counter takes <c>UPDLOCK, ROWLOCK</c> without <c>HOLDLOCK</c>.
/// </summary>
public sealed class SqlServerSequentialRaceTests(SqlServerFixture fixture) : ConformanceTests(fixture), IClassFixture<SqlServerFixture>
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);

    private SpoModel? _model;

    private SpoModel Model => _model ??= new SpoModelBuilder().AddModule<SequentialModule>().UseLockWait(TimeSpan.FromSeconds(45)).Build(NewProvider());

    private static SaInvoice Invoice(ISpoObjectSpace space, string device = "DEV1")
    {
        var invoice = space.CreateObject<SaInvoice>();
        (invoice.DeviceCode, invoice.Year, invoice.Status) = (device, 2026, 2);
        return invoice;
    }

    private List<long> Numbers() =>
        [.. Db.Rows("SELECT \"Number\" FROM \"SaInvoice\"").Select(r => Convert.ToInt64(r[0], CultureInfo.InvariantCulture)).Order()];

    private async Task<(Exception? Error, List<int> Attempts)> RunSnapshotCounterConflict(int retries)
    {
        using (var seed = Open(Model))
        {
            Invoice(seed);
            seed.CommitChanges();
        }

        await using var other = Open(Model);
        await using var snapshot = Open(Model);
        var snapshotTaken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var otherSaved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = new List<int>();

        var running = Task.Run(() => Record.ExceptionAsync(() => snapshot.ExecuteInTransactionAsync(async scope =>
        {
            attempts.Add(scope.Attempt);
            // The first read fixes the SNAPSHOT transaction's version point before `other` moves the counter.
            Assert.Null(await snapshot.GetObjectByKeyAsync<SaInvoice>(Guid.NewGuid()));
            if (scope.Attempt == 1)
            {
                snapshotTaken.TrySetResult();
                await otherSaved.Task.WaitAsync(Limit);
            }
            Invoice(snapshot);
            await snapshot.CommitChangesAsync();
        }, new SpoTransactionOptions { Isolation = SpoIsolationLevel.RepeatableRead, Retries = retries })));

        await Task.WhenAny(snapshotTaken.Task, running);
        Assert.True(snapshotTaken.Task.IsCompletedSuccessfully, running.Exception?.ToString());
        Invoice(other);
        await other.CommitChangesAsync();
        otherSaved.SetResult();
        return (await running.WaitAsync(Limit), attempts);
    }

    [ConformanceFact]
    public async Task UnderSnapshotACounterUpdatedSinceTheSnapshotStartedGivesTheTypedSerializationError()
    {
        var (error, attempts) = await RunSnapshotCounterConflict(retries: 0);

        var serialization = Assert.IsType<SpoSerializationException>(error);
        Assert.Equal("SPO1115", serialization.Code);
        Assert.Equal([1], attempts);
        Assert.Equal([1L, 2L], Numbers());
    }

    [ConformanceFact]
    public async Task ARetryResolvesTheSnapshotCounterConflictWithoutAGapOrDuplicate()
    {
        var (error, attempts) = await RunSnapshotCounterConflict(retries: 2);

        Assert.Null(error);
        Assert.Equal([1, 2], attempts);
        Assert.Equal([1L, 2L, 3L], Numbers());
    }

    [ConformanceFact]
    public async Task TwoConcurrentBlocksStartingNeighbouringSeriesHoldNoRangeLockAndNeverDeadlock()
    {
        var model = new SpoModelBuilder().AddModule<SqRaceModule>().UseLockWait(TimeSpan.FromSeconds(45)).Build(NewProvider());
        Open(model).Dispose();
        await using var first = Open(model);
        await using var second = Open(model);
        var firstCreated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCreated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var t1 = Task.Run(() => first.ExecuteInTransactionAsync(async _ =>
        {
            first.CreateObject<SqRaceDoc>().DeviceCode = "DEV1";
            await first.CommitChangesAsync();
            firstCreated.SetResult();
            await secondCreated.Task.WaitAsync(Limit);
        }));

        var t2 = Task.Run(() => second.ExecuteInTransactionAsync(async _ =>
        {
            second.CreateObject<SqRaceDoc>().DeviceCode = "DEV2";
            await second.CommitChangesAsync();
            secondCreated.SetResult();
            await firstCreated.Task.WaitAsync(Limit);
        }));

        await Task.WhenAll(t1, t2).WaitAsync(Limit);
        var numbers = Db.Rows("SELECT \"Number\" FROM \"SqRaceDoc\"").Select(r => Convert.ToInt64(r[0], CultureInfo.InvariantCulture)).Order().ToList();
        Assert.Equal([1L, 1L], numbers);
    }
}
