using System.Globalization;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Sequential numbers under concurrent use (card P1.F8.5, D-87, D-86): parallel savers, the first use of a series by two savers
/// at once, a saver that waits too long for a counter, the administrative calls against a saver, and two first opens of an
/// empty database at once.
/// </summary>
/// <remarks>
/// Every participant has its own ObjectSpace, so its own connection. The assertions are about sets and counts, never about which
/// participant came first; the tests wait on signals, never on a sleep, and every wait has a limit.
/// </remarks>
public abstract class SequentialConcurrencyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);

    // A lock wait long enough that a saver waits for the savers in front of it instead of giving up.
    private SpoModel Model() => new SpoModelBuilder().AddModule<SequentialModule>().UseLockWait(TimeSpan.FromSeconds(30)).Build(NewProvider());

    private static SaInvoice Invoice(ISpoObjectSpace space, string device = "DEV1")
    {
        var invoice = space.CreateObject<SaInvoice>();
        (invoice.DeviceCode, invoice.Year, invoice.Status) = (device, 2026, 2);
        return invoice;
    }

    private long Scalar(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    private List<long> Numbers(string device) =>
        [.. Db.Rows($"SELECT \"Number\" FROM \"SaInvoice\" WHERE \"DeviceCode\" = '{device}'").Select(r => Convert.ToInt64(r[0], CultureInfo.InvariantCulture)).Order()];

    private static List<long> OneTo(int count) => [.. Enumerable.Range(1, count).Select(n => (long)n)];

    // The numbers of a series are exactly 1 to count; a failure names the missing and the unexpected numbers.
    private void AssertNumbers(string device, int count)
    {
        var (stored, expected) = (Numbers(device), OneTo(count));
        Assert.True(stored.SequenceEqual(expected),
            $"{device}: {stored.Count} numbers stored, {count} expected; missing [{string.Join(", ", expected.Except(stored))}], " +
            $"unexpected or twice [{string.Join(", ", stored.GroupBy(n => n).Where(g => g.Count() > 1 || g.Key > count || g.Key < 1).Select(g => g.Key))}].");
    }

    // A commit that waited longer than the lock wait is tried again, and nothing else is: its numbers went back, so the retry
    // takes its place in the queue again. Any other error fails the test.
    private static void Save(ISpoObjectSpace space)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                space.CommitChanges();
                return;
            }
            catch (SpoLockTimeoutException) when (attempt < 50)
            {
            }
        }
    }

    private static string Describe(int saver, string device, int save, Exception failure)
    {
        var text = new System.Text.StringBuilder().Append(CultureInfo.InvariantCulture, $"Saver {saver} ({device}), save {save + 1}:");
        for (var error = failure; error is not null; error = error.InnerException)
        {
            text.Append(CultureInfo.InvariantCulture, $" [{error.GetType().FullName}");
            // The database's own error number or state, whatever the driver calls it.
            foreach (var name in new[] { "Number", "SqlState", "SqliteErrorCode", "Code" })
                if (error.GetType().GetProperty(name)?.GetValue(error) is { } value)
                    text.Append(CultureInfo.InvariantCulture, $" {name}={value}");
            text.Append(CultureInfo.InvariantCulture, $": {error.Message}]");
        }
        return text.ToString();
    }

    // Savers that start together, each with its own ObjectSpace, each saving one invoice per commit.
    private Task RunSavers(SpoModel model, int savers, int saves, Func<int, string> deviceOf) =>
        RunSaversBy(model, savers, saves, (saver, _) => deviceOf(saver));

    // The same, with the series chosen per save.
    private async Task RunSaversBy(SpoModel model, int savers, int saves, Func<int, int, string> deviceOf)
    {
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, savers).Select(saver => Task.Run(async () =>
        {
            using var space = Open(model);
            await go.Task.WaitAsync(Limit);
            for (var i = 0; i < saves; i++)
            {
                Invoice(space, deviceOf(saver, i));
                try
                {
                    Save(space);
                }
                catch (Exception failure)
                {
                    // Which saver, which save, and the whole chain of errors down to the database's own: a failure that shows
                    // only under load must say what it was the one time it happens.
                    throw new InvalidOperationException(Describe(saver, deviceOf(saver, i), i, failure), failure);
                }
            }
        })).ToArray();
        go.SetResult();
        await Task.WhenAll(tasks).WaitAsync(Limit);
    }

    [ConformanceFact]
    public async Task TwoFirstOpensOfAnEmptyDatabaseAtOnceBothSucceed()
    {
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Each opener has its own model, as two instances of an application have: each checks or creates the schema itself.
        var openers = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            var model = Model();
            await go.Task.WaitAsync(Limit);
            using var space = Open(model);
            Invoice(space);
            Save(space);
        })).ToArray();
        go.SetResult();

        await Task.WhenAll(openers).WaitAsync(Limit);

        Assert.Contains("spo_sequence", Db.TableNames());
        Assert.Equal(OneTo(4), Numbers("DEV1"));
    }

    [ConformanceFact]
    public async Task ParallelSaversOfOneSeriesLeaveNoGapAndNoDuplicate()
    {
        var model = Model();
        Open(model).Dispose();

        await RunSavers(model, savers: 8, saves: 25, _ => "DEV1");

        AssertNumbers("DEV1", 200);
        // The number with one series for the whole class went through the same savers.
        Assert.Equal(200L, Scalar("SELECT count(DISTINCT \"Ticket\") FROM \"SaInvoice\""));
        Assert.Equal((1L, 200L), (Scalar("SELECT min(\"Ticket\") FROM \"SaInvoice\""), Scalar("SELECT max(\"Ticket\") FROM \"SaInvoice\"")));
        Assert.Equal(201L, Scalar("SELECT \"next_value\" FROM \"spo_sequence\" WHERE \"field_no\" = 4"));
    }

    [ConformanceFact]
    public async Task ParallelSaversOfThreeSeriesNumberEachSeriesByItself()
    {
        var model = Model();
        Open(model).Dispose();

        await RunSavers(model, savers: 8, saves: 25, saver => "DEV" + (saver % 3));

        // Savers 0, 3, 6 / 1, 4, 7 / 2, 5.
        AssertNumbers("DEV0", 75);
        AssertNumbers("DEV1", 75);
        AssertNumbers("DEV2", 50);
        Assert.Equal(200L, Scalar("SELECT count(DISTINCT \"Ticket\") FROM \"SaInvoice\""));
    }

    [ConformanceFact]
    public async Task ParallelSaversThatStartNewSeriesBetweenExistingOnesNeverDeadlock()
    {
        var model = Model();
        Open(model).Dispose();

        // Every other save starts a series of its own, the path where a new counter key goes between the keys other savers
        // lock; the saves in between continue one of three shared series and the class-wide series. On SQL Server the counter
        // lookup took shared range locks that two savers then converted, a deadlock (SPO1114) between savers of different series.
        const int savers = 8, saves = 20;
        await RunSavers(model, savers, saves, saver => "OLD" + (saver % 3));
        await RunSaversBy(model, savers, saves, (saver, save) => save % 2 == 0
            ? $"N{saver.ToString(CultureInfo.InvariantCulture)}-{save.ToString(CultureInfo.InvariantCulture)}"
            : "OLD" + (saver % 3));

        for (var saver = 0; saver < savers; saver++)
            for (var save = 0; save < saves; save += 2)
                AssertNumbers($"N{saver.ToString(CultureInfo.InvariantCulture)}-{save.ToString(CultureInfo.InvariantCulture)}", 1);
        // Savers 0, 3, 6 / 1, 4, 7 / 2, 5: twenty saves each before, ten each now.
        AssertNumbers("OLD0", 3 * 30);
        AssertNumbers("OLD1", 3 * 30);
        AssertNumbers("OLD2", 2 * 30);
        Assert.Equal(2L * savers * saves, Scalar("SELECT count(DISTINCT \"Ticket\") FROM \"SaInvoice\""));
    }

    [ConformanceFact]
    public async Task TwoSaversThatStartANewSeriesAtTheSameMomentGetOneAndTwo()
    {
        var model = Model();
        Open(model).Dispose();

        // Ten new series, each started by two savers at once.
        for (var round = 0; round < 10; round++)
        {
            var device = "NEW" + round.ToString(CultureInfo.InvariantCulture);
            await RunSavers(model, savers: 2, saves: 1, _ => device);
            AssertNumbers(device, 2);
        }
    }

    // A second ObjectSpace runs `work` inside a block and then holds the block open until the returned release is set.
    private static async Task<(Task Holding, TaskCompletionSource Release)> HoldAfter(ISpoObjectSpace holder, Func<Task> work)
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holding = Task.Run(() => holder.ExecuteInTransactionAsync(async _ =>
        {
            await work();
            held.SetResult();
            await release.Task.WaitAsync(Limit);
        }));
        await Task.WhenAny(held.Task, holding);
        Assert.True(held.Task.IsCompletedSuccessfully, holding.Exception?.ToString());
        return (holding, release);
    }

    [ConformanceFact]
    public async Task ASaverThatWaitsLongerThanTheLockWaitGetsTheTypedErrorAndItsNumbersAreNotUsed()
    {
        var model = Model();
        await using var holder = Open(model);
        await using var waiter = Open(model);
        Invoice(holder);
        await holder.CommitChangesAsync();

        // The holder saves the second invoice inside a block and keeps the block, and so the counter, until it is released.
        var (holding, release) = await HoldAfter(holder, async () =>
        {
            Invoice(holder);
            await holder.CommitChangesAsync();
        });
        var blocked = Invoice(waiter);
        try
        {
            var error = await Record.ExceptionAsync(() => waiter.ExecuteInTransactionAsync(
                _ => waiter.CommitChangesAsync(), new SpoTransactionOptions { LockWait = TimeSpan.FromSeconds(1) }));
            Assert.IsType<SpoLockTimeoutException>(error);
            // Nothing of the waiter was written, and the number left its object.
            Assert.Equal(0L, blocked.Number);
            Assert.Null(blocked.Ticket);
        }
        finally
        {
            release.SetResult();
        }
        await holding.WaitAsync(Limit);

        await waiter.CommitChangesAsync();
        Assert.Equal(3L, blocked.Number);
        Assert.Equal(OneTo(3), Numbers("DEV1"));
    }

    [ConformanceFact]
    public async Task SetNextNumberBehindASaverThatHoldsTheCounterWaitsAndThenStartsTheSeriesThere()
    {
        var model = Model();
        await using var holder = Open(model);
        await using var admin = Open(model);
        var (holding, release) = await HoldAfter(holder, async () =>
        {
            Invoice(holder);
            await holder.CommitChangesAsync();
        });

        // The call waits for the saver's transaction; when that has ended, the counter is 2 and the start is above it.
        var setting = Task.Run(() => admin.SetNextNumberAsync(SaInvoice.NumberSeries("DEV1", 2026), 100));
        release.SetResult();
        await holding.WaitAsync(Limit);
        await setting.WaitAsync(Limit);

        var next = Invoice(admin);
        await admin.CommitChangesAsync();
        Assert.Equal(100L, next.Number);
        Assert.Equal([1L, 100L], Numbers("DEV1"));
    }

    [ConformanceFact]
    public async Task ASaverBehindSetNextNumberThatHoldsTheCounterGetsTheNewStart()
    {
        var model = Model();
        await using var admin = Open(model);
        await using var saver = Open(model);
        Invoice(saver);
        await saver.CommitChangesAsync();

        var (holding, release) = await HoldAfter(admin, () => admin.SetNextNumberAsync(SaInvoice.NumberSeries("DEV1", 2026), 100));
        var invoice = Invoice(saver);
        // The saver waits for the block that set the counter; no number below the new start is given once that block has ended.
        var saving = Task.Run(() => saver.CommitChangesAsync());
        release.SetResult();
        await holding.WaitAsync(Limit);
        await saving.WaitAsync(Limit);

        Assert.Equal(100L, invoice.Number);
        Assert.Equal([1L, 100L], Numbers("DEV1"));
    }

    [ConformanceFact]
    public async Task ARepairNeverLowersACounterThatAnotherTransactionRaisedMeanwhile()
    {
        var model = Model();
        await using var admin = Open(model);
        await using var checker = Open(model);
        Invoice(admin);
        Invoice(admin);
        Invoice(admin);
        await admin.CommitChangesAsync();
        // Behind its numbers: 2, with 3 stored.
        Db.Execute("UPDATE \"spo_sequence\" SET \"next_value\" = 2 WHERE \"field_no\" = 4");

        // Another transaction raises the counter to 100 and has not committed yet.
        var (holding, release) = await HoldAfter(admin, () => admin.SetNextNumberAsync(SaInvoice.NumberSeries("DEV1", 2026), 100));
        var checking = Task.Run(() => checker.CheckNumbersAsync<SaInvoice>(i => i.Number, repair: true));
        release.SetResult();
        await holding.WaitAsync(Limit);
        var check = await checking.WaitAsync(Limit);

        // Whatever the check read (the counter before or after the other transaction), the counter is where that transaction put it.
        Assert.Equal(100L, Scalar("SELECT \"next_value\" FROM \"spo_sequence\" WHERE \"field_no\" = 4"));
        Assert.False(check.HasCountersBehind);
    }
}
