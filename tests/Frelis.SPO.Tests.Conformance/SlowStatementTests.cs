using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The slow-statement warning (card P1.F23.3, D-120): per data layer, a threshold of one second by default (zero is off); a statement that took the threshold or
/// longer is warned about once and then at every tenth run of the same text, with the duration, the operation, the entity and the SQL text without values. The
/// clock is injected, so the times are exact. On every provider, with a real database.
/// </summary>
public abstract class SlowStatementTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Marker = "MARKER-slow-value-9d4c";

    // A clock the test moves: every statement "takes" the step the test set, because the trace advances it right after the statement started.
    private sealed class StepClock : TimeProvider
    {
        private long now;

        public TimeSpan Step { get; set; }

        public bool Armed { get; set; }

        public void Advance() => Interlocked.Add(ref now, (long)(Step.TotalSeconds * TimestampFrequency));

        public override long GetTimestamp() => Interlocked.Read(ref now);

        public override long TimestampFrequency => 1_000_000_000;
    }

    private sealed class Recorder(StepClock clock) : ISpoTrace
    {
        public List<string> Slow { get; } = [];

        public List<string> Texts { get; } = [];

        public bool IsActive => true;

        public void CommandStart(SpoTraceCommand command)
        {
            Texts.Add(command.Sql);
            if (clock.Armed)
                clock.Advance();
        }

        public void FirstRow(SpoTraceCommand command)
        {
        }

        public void CommandFinish(SpoTraceCommand command)
        {
        }

        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception)
        {
        }

        public void Message(SpoTraceEvent id, string message)
        {
            Texts.Add(message);
            if (id == SpoTraceEvent.SlowStatement)
                Slow.Add(message);
        }
    }

    private (SpoModel Model, StepClock Clock, Recorder Trace) Setup(TimeSpan? threshold)
    {
        var clock = new StepClock();
        var trace = new Recorder(clock);
        var builder = new SpoModelBuilder().AddModule<MeterModule>().UseTablePrefix("sl_").UseTrace(trace).UseClock(clock);
        if (threshold is { } limit)
            builder.UseSlowStatementThreshold(limit);
        return (builder.Build(NewProvider()), clock, trace);
    }

    private static void Run(ISpoObjectSpace space, int times)
    {
        for (var i = 0; i < times; i++)
            _ = space.Query<MtrItem>().Where(x => x.Name != Marker).ToList();
    }

    private ISpoObjectSpace Prepared(SpoModel model)
    {
        var space = Open(model);
        space.CreateObject<MtrItem>().Name = Marker + "-row";
        space.CommitChanges();
        Run(space, 1); // everything the first use of the model does is behind us
        return space;
    }

    [ConformanceFact]
    [EnglishMessages]
    public void JustUnderTheThresholdNothingIsWarnedAndJustOverOneWarningIs()
    {
        var (model, clock, trace) = Setup(threshold: null); // the default: one second
        using var space = Prepared(model);
        trace.Slow.Clear();
        clock.Armed = true;

        clock.Step = TimeSpan.FromMilliseconds(999);
        Run(space, 3);
        Assert.Empty(trace.Slow);

        clock.Step = TimeSpan.FromMilliseconds(1001);
        Run(space, 1);
        var line = Assert.Single(trace.Slow);
        Assert.Contains("1.001 s", line, StringComparison.Ordinal);
        Assert.Contains("(the limit is 1 s)", line, StringComparison.Ordinal);
        Assert.Contains("Query", line, StringComparison.Ordinal);
        Assert.Contains("MtrItem", line, StringComparison.Ordinal);
        Assert.Contains("SELECT", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Marker, line, StringComparison.Ordinal); // the text has parameter markers, never a value
    }

    [ConformanceFact]
    public void TheRateLimitHoldsOverAHundredSlowRuns()
    {
        var (model, clock, trace) = Setup(TimeSpan.FromMilliseconds(500));
        using var space = Prepared(model);
        trace.Slow.Clear();
        clock.Armed = true;
        clock.Step = TimeSpan.FromSeconds(2);

        Run(space, 100);

        // The first run, then every tenth: 1, 10, 20, ... 100.
        Assert.Equal(11, trace.Slow.Count);
        Assert.DoesNotContain(trace.Texts, t => t.Contains(Marker, StringComparison.Ordinal));
    }

    [ConformanceFact]
    public void AThresholdOfZeroSwitchesTheWarningOff()
    {
        var (model, clock, trace) = Setup(TimeSpan.Zero);
        using var space = Prepared(model);
        trace.Slow.Clear();
        clock.Armed = true;
        clock.Step = TimeSpan.FromMinutes(5);

        Run(space, 20);

        Assert.Empty(trace.Slow);
    }
}
