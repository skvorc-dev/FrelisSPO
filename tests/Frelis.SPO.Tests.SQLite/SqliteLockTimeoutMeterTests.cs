using System.Diagnostics.Metrics;
using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>Card P1.F23.3: a commit that gives up waiting for the write lock another connection holds moves <c>spo.lock.timeouts</c>.</summary>
[Collection(ProcessListenerCollection.Name)]
public sealed class SqliteLockTimeoutMeterTests : IDisposable
{
    private readonly SqliteDatabase _db = new();

    public void Dispose() => _db.Dispose();

    [Fact]
    public void ACommitThatTimesOutOnTheWriteLockMovesTheLockTimeoutCounter()
    {
        var model = new SpoModelBuilder().AddModule<MeterModule>().UseTablePrefix("lt_").UseLockWait(TimeSpan.FromSeconds(1)).Build(new SqliteProvider());
        model.OpenObjectSpace(_db.ConnectionString).Dispose(); // creates the table

        var seen = new List<(double Value, string Unit)>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == SpoMetrics.MeterName && instrument.Name == "spo.lock.timeouts")
                    l.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
        {
            lock (seen)
                seen.Add((value, instrument.Unit ?? string.Empty));
        });
        listener.Start();

        using var space = model.OpenObjectSpace(_db.ConnectionString);
        space.CreateObject<MtrItem>().Name = "waits";
        using (var holder = new SqliteConnection(_db.ConnectionString))
        {
            holder.Open();
            using var held = holder.BeginTransaction(); // the write lock

            Assert.Throws<SpoLockTimeoutException>(space.CommitChanges);
        }

        lock (seen)
            Assert.Contains(seen, m => m.Value == 1 && m.Unit == "{timeout}");
    }
}
