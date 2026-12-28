#pragma warning disable SPO0090 // Each fixture batch is committed separately.
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Checks that the counter finds the highest stored number through its series index (D-87).</summary>
public abstract class SequentialSeedTests(ProviderFixture fixture, ITestOutputHelper output) : ConformanceTests(fixture)
{
    private const int Stored = 20_000;

    private static SaInvoice Invoice(ISpoObjectSpace space, string device)
    {
        var invoice = space.CreateObject<SaInvoice>();
        (invoice.DeviceCode, invoice.Year, invoice.Status) = (device, 2026, 2);
        return invoice;
    }

    [ConformanceFact]
    public void ShortAndLongSeriesUseTheSameIndexedCounterWork()
    {
        var provider = NewProvider();
        var trace = new RecordingTrace { IsActive = false };
        var model = new SpoModelBuilder().AddModule<SequentialModule>().UseTrace(trace).Build(provider);
        using (var fill = Open(model))
        {
            for (var batch = 0; batch < Stored / 2_000; batch++)
            {
                for (var i = 0; i < 2_000; i++)
                    Invoice(fill, "LONG");
                fill.CommitChanges();
            }
            Invoice(fill, "SHORT");
            fill.CommitChanges();
        }

        using var space = Open(model);
        // Open and warm the space before capturing the saves. Remove the counters to exercise seeding from stored rows.
        Invoice(space, "WARM");
        space.CommitChanges();
        Db.Execute("DELETE FROM \"spo_sequence\"");
        trace.IsActive = true;

        Assert.Equal(Save("SHORT", 2), Save("LONG", Stored + 1));
        Assert.Equal(Save("SHORT", 3), Save("LONG", Stored + 2));

        // The counter uses this MAX and the conditions of the filtered unique index. Verify the access path for both series.
        AssertIndexedPlan("'SHORT'");
        AssertIndexedPlan("'LONG'");

        (SpoTraceOperation Operation, string Sql, int Parameters, int? Rows)[] Save(string device, long expected)
        {
            trace.Clear();
            var invoice = Invoice(space, device);
            space.CommitChanges();
            Assert.Equal(expected, invoice.Number);
            var commands = trace.Entries.Where(static entry => entry.Id == SpoTraceEvent.CommandFinish)
                .Select(static entry => Assert.IsType<SpoTraceCommand>(entry.Command))
                .Select(static command => (command.Operation, command.Sql, command.Parameters.Count, command.Rows)).ToArray();
            var counter = Assert.Single(commands, command => command.Sql.Contains("spo_sequence", StringComparison.OrdinalIgnoreCase)
                && command.Sql.Contains(nameof(SaInvoice.DeviceCode), StringComparison.Ordinal)
                && command.Sql.Contains(nameof(SaInvoice.Year), StringComparison.Ordinal));
            Assert.Equal(1, counter.Rows);
            return commands;
        }

        void AssertIndexedPlan(string deviceLiteral)
        {
            const string index = "ux_SaInvoice_DeviceCode_Year_Number";
            var plan = Db.QueryPlan($"""
                SELECT MAX("Number") FROM "SaInvoice" WHERE "DeviceCode" = {deviceLiteral} AND "Year" = 2026 AND "Number" IS NOT NULL AND "Number" <> 0
                """);
            var indexAccess = provider.Name switch
            {
                "SQLite" => "SEARCH",
                "PostgreSQL" => "Index",
                "SQL Server" => "Index Seek",
                _ => "Index",
            };
            output.WriteLine(plan);
            Assert.Contains(plan.Split('\n'), line => line.Contains(index, StringComparison.Ordinal) && line.Contains(indexAccess, StringComparison.Ordinal));
        }
    }
}
