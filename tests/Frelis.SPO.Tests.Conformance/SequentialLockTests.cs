using System.Globalization;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// A counter and a row lock in a deadlock (card P1.F8.5, D-87, D-86), on the providers that lock rows: PostgreSQL and SQL Server.
/// SQLite has no row locks (a block holds the database write lock), so its project does not register this class.
/// </summary>
/// <remarks>Signals, no sleeps; every wait has a limit. The model's lock wait is far longer than a database needs to find a deadlock.</remarks>
public abstract class SequentialLockTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    /// <summary>The longest any wait of a test takes.</summary>
    protected static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);

    private SpoModel? _model;

    /// <summary>One model for the test, with a lock wait of 45 seconds.</summary>
    protected SpoModel Model => _model ??= new SpoModelBuilder().AddModule<SequentialModule>().UseLockWait(TimeSpan.FromSeconds(45)).Build(NewProvider());

    /// <summary>A new invoice of the one series the tests use; its number is assigned at the insert.</summary>
    protected static SaInvoice Invoice(ISpoObjectSpace space)
    {
        var invoice = space.CreateObject<SaInvoice>();
        (invoice.DeviceCode, invoice.Year, invoice.Status) = ("DEV1", 2026, 2);
        return invoice;
    }

    /// <summary>The stored numbers of the series, in order.</summary>
    protected List<long> Numbers() =>
        [.. Db.Rows("SELECT \"Number\" FROM \"SaInvoice\"").Select(r => Convert.ToInt64(r[0], CultureInfo.InvariantCulture)).Order()];

    // The left block holds the row of a stored invoice and then saves, which needs the counter; the right block has saved, so it
    // holds the counter, and then asks for the row. Each waits for what the other holds: the database ends one of them.
    private async Task<(Exception? Error, List<int> Attempts)[]> RunRowAgainstCounter(SpoTransactionOptions? options)
    {
        Guid row;
        using (var seed = Open(Model))
        {
            var first = Invoice(seed);
            seed.CommitChanges();
            row = first.Id;
        }
        await using var left = Open(Model);
        await using var right = Open(Model);
        var leftHolds = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rightHolds = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<(Exception? Error, List<int> Attempts)> Run(ISpoObjectSpace space, bool rowFirst, TaskCompletionSource holding, TaskCompletionSource other)
        {
            var attempts = new List<int>();
            var error = await Record.ExceptionAsync(() => space.ExecuteInTransactionAsync(async scope =>
            {
                attempts.Add(scope.Attempt);
                async Task LockRow() => Assert.NotNull(await space.GetForUpdateAsync<SaInvoice>(row, SpoLockMode.Exclusive));
                async Task TakeCounter()
                {
                    // Made inside the block: a retried block starts from an ObjectSpace without changes.
                    Invoice(space);
                    await space.CommitChangesAsync();
                }

                await (rowFirst ? LockRow() : TakeCounter());
                if (scope.Attempt == 1)
                {
                    // Only the first run waits for the other block to hold its part: that is what makes the deadlock.
                    holding.TrySetResult();
                    await other.Task.WaitAsync(Limit);
                }
                await (rowFirst ? TakeCounter() : LockRow());
            }, options));
            return (error, attempts);
        }

        return await Task.WhenAll(
            Task.Run(() => Run(left, rowFirst: true, leftHolds, rightHolds)),
            Task.Run(() => Run(right, rowFirst: false, rightHolds, leftHolds))).WaitAsync(Limit);
    }

    [ConformanceFact]
    public async Task ARowLockAndACounterInADeadlockEndOneBlockWithTheTypedErrorAndItsNumberIsNotUsed()
    {
        var results = await RunRowAgainstCounter(null);

        var victim = Assert.Single(results, result => result.Error is not null);
        var deadlock = Assert.IsType<SpoDeadlockException>(victim.Error);
        Assert.Equal("SPO1114", deadlock.Code);
        Assert.All(results, result => Assert.Equal([1], result.Attempts)); // no retry was asked for
        // The seed and the block that went through: 1 and 2, whichever block it was.
        Assert.Equal([1L, 2L], Numbers());
    }

    [ConformanceFact]
    public async Task WithRetriesTheBlockThatLostTheDeadlockRunsAgainAndTheNumbersHaveNoGap()
    {
        var results = await RunRowAgainstCounter(new SpoTransactionOptions { Retries = 3 });

        Assert.All(results, result => Assert.Null(result.Error));
        Assert.Single(results, result => result.Attempts.SequenceEqual([1]));
        Assert.Single(results, result => result.Attempts.Count > 1);
        Assert.Equal([1L, 2L, 3L], Numbers());
    }
}
