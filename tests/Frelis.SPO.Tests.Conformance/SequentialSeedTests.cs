#pragma warning disable SPO0090 // these tests commit once per pass on purpose: each pass is the commit they count, time or order
using System.Diagnostics;
using System.Globalization;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The cost of the start value in the counter statement (card P1.F8.5, D-87): the statement reads the highest stored number of
/// the series on every save, also when the counter exists. Through the unique index that is one step, whatever the series holds.
/// </summary>
/// <remarks>
/// The test writes its times to the test output, so a run on a real server shows them. Its assertion is loose on purpose: it
/// fails when saving into a long series costs a multiple of saving into a short one, which a scan of the series would cause on
/// a table this size, and not on the noise of a shared machine.
/// </remarks>
public abstract class SequentialSeedTests(ProviderFixture fixture, ITestOutputHelper output) : ConformanceTests(fixture)
{
    private const int Stored = 20_000;
    private const int Saves = 200;

    private static void Invoice(ISpoObjectSpace space, string device)
    {
        var invoice = space.CreateObject<SaInvoice>();
        (invoice.DeviceCode, invoice.Year, invoice.Status) = (device, 2026, 2);
    }

    private static TimeSpan TimeSaves(ISpoObjectSpace space, string device)
    {
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < Saves; i++)
        {
            Invoice(space, device);
            space.CommitChanges();
        }
        return watch.Elapsed;
    }

    [ConformanceFact]
    public void SavingIntoALongSeriesCostsWhatSavingIntoAShortOneCosts()
    {
        var model = new SpoModelBuilder().AddModule<SequentialModule>().Build(NewProvider());
        // A series with many numbers, written in a few large commits.
        using (var fill = Open(model))
        {
            for (var batch = 0; batch < Stored / 2_000; batch++)
            {
                for (var i = 0; i < 2_000; i++)
                    Invoice(fill, "LONG");
                fill.CommitChanges();
            }
        }
        using var space = Open(model);
        // Once through each path before the clock runs.
        Invoice(space, "WARM");
        space.CommitChanges();

        var shortSeries = TimeSaves(space, "SHORT");
        var longSeries = TimeSaves(space, "LONG");

        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{NewProvider().Name}: {Saves} single saves into a new series {shortSeries.TotalMilliseconds:F0} ms, into a series of {Stored} numbers {longSeries.TotalMilliseconds:F0} ms " +
            $"({longSeries.TotalMilliseconds / Saves:F2} ms a save, ratio {longSeries.TotalMilliseconds / Math.Max(shortSeries.TotalMilliseconds, 1):F2})"));
        Assert.Equal(Stored + Saves, Convert.ToInt64(Db.Scalar("SELECT max(\"Number\") FROM \"SaInvoice\" WHERE \"DeviceCode\" = 'LONG'"), CultureInfo.InvariantCulture));
        Assert.True(longSeries < shortSeries * 4 + TimeSpan.FromSeconds(2),
            $"Saving into the long series took {longSeries.TotalMilliseconds:F0} ms, into the short one {shortSeries.TotalMilliseconds:F0} ms.");
    }
}
