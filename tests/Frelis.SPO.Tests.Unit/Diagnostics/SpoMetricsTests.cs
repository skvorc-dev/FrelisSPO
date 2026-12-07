using System.Diagnostics.Metrics;
using Frelis.SPO.Core.Diagnostics;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Diagnostics;

/// <summary>The instruments are a contract: a dashboard written against their names and units keeps working (card P1.F23.3). A change needs the public API compatibility note.</summary>
[Collection(ProcessListenerCollection.Name)]
public sealed class SpoMetricsTests
{
    [Fact]
    public void TheMeterIsNamedAndEveryInstrumentKeepsItsNameAndUnit()
    {
        Assert.Equal("Frelis.SPO", SpoMetrics.MeterName);
        var published = new List<(string Name, string Unit)>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, _) =>
            {
                if (instrument.Meter.Name == SpoMetrics.MeterName)
                    lock (published)
                        published.Add((instrument.Name, instrument.Unit ?? string.Empty));
            },
        };
        _ = SpoMetrics.Instruments; // makes the meter and its instruments before the listener looks
        listener.Start();

        Assert.Equal(SpoMetrics.Instruments.OrderBy(i => i.Name, StringComparer.Ordinal), published.OrderBy(i => i.Name, StringComparer.Ordinal));
        Assert.Equal(
            [("spo.commit.duration", "s"), ("spo.query.duration", "s"), ("spo.command.duration", "s"), ("spo.commit.objects", "{object}"), ("spo.retry.attempts", "{attempt}"),
             ("spo.lock.timeouts", "{timeout}"), ("spo.concurrency.conflicts", "{conflict}"), ("spo.objectspace.open", "{objectspace}"), ("spo.cache.hits", "{lookup}"),
             ("spo.cache.misses", "{lookup}"), ("spo.cache.uncacheable", "{statement}"), ("spo.cache.evictions", "{entry}"), ("spo.batch.executed", "{batch}"),
             ("spo.batch.rows", "{row}"), ("spo.batch.reruns", "{rerun}"), ("spo.batch.reruns.passed", "{rerun}"), ("spo.batch.fallbacks", "{row}")],
            SpoMetrics.Instruments);
    }

    [Fact]
    public void TheTagsHaveOnlyTheKnownNamesAndNoValue()
    {
        var tags = SpoMetrics.Tags("SQL Server", "archive", "Shop.Order", "insert");

        Assert.Equal(["db.system.name", "spo.datalayer", "spo.entity", "spo.operation"], tags.Select(t => t.Key));
        Assert.Equal(["microsoft.sql_server", "archive", "Shop.Order", "insert"], tags.Select(t => t.Value?.ToString()));
        Assert.Single(SpoMetrics.Tags("SQLite", null));
    }

    [Theory]
    [InlineData(SpoTraceOperation.Get, "get")]
    [InlineData(SpoTraceOperation.Query, "query")]
    [InlineData(SpoTraceOperation.Load, "load")]
    [InlineData(SpoTraceOperation.Insert, "insert")]
    [InlineData(SpoTraceOperation.Update, "update")]
    [InlineData(SpoTraceOperation.Delete, "delete")]
    [InlineData(SpoTraceOperation.Schema, "schema")]
    [InlineData(SpoTraceOperation.Raw, "raw")]
    public void EveryStatementOperationHasAMetricName(SpoTraceOperation operation, string name) => Assert.Equal(name, SpoMetrics.OperationName(operation));
}
