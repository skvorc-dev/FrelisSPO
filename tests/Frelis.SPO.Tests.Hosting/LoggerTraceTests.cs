using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Hosting;
using Xunit;

namespace Frelis.SPO.Tests.Hosting;

/// <summary>The logging bridge: the trace writes to the logger <c>Frelis.SPO</c>, never with a value or a connection string (card P1.F9.3b).</summary>
public sealed class LoggerTraceTests
{
    private const string Marker = "MARKER5E1B";
    private static readonly string Entity = typeof(HsNote).FullName!; // Safe: a named class has a full name.

    private static ServiceProvider Services(TempDatabase db, LogCapture capture, SpoModelDefinition? definition = null) =>
        new ServiceCollection()
            .AddLogging(l => l.SetMinimumLevel(LogLevel.Trace).AddProvider(capture))
            .AddSpo(definition ?? HostingModel.Definition(), o => (o.Database, o.ConnectionString) = ("sqlite", db.ConnectionString))
            .BuildServiceProvider();

    private static void CommitAndQuery(ServiceProvider provider)
    {
        using var space = provider.GetRequiredService<ISpoObjectSpaceFactory>().CreateObjectSpace();
        space.CreateObject<HsNote>().Text = Marker + "-value";
        space.CommitChanges();
        Assert.Single(space.Query<HsNote>().Where(n => n.Text == Marker + "-value").ToList());
    }

    [Fact]
    public void ACommitAndAQueryWriteTheirEventsWithTheTraceIdsAndNoValue()
    {
        using var db = new TempDatabase(Marker);
        var capture = new LogCapture();
        using (var provider = Services(db, capture))
            CommitAndQuery(provider);

        var lines = capture.Lines.Where(l => l.Category.StartsWith(SpoLoggerTrace.Category, StringComparison.Ordinal)).ToList();
        Assert.Contains(lines, l => l.Level == LogLevel.Trace && l.Id.Id == (int)SpoTraceEvent.CommandStart);
        Assert.Contains(lines, l => l.Level == LogLevel.Debug && l.Id.Id == (int)SpoTraceEvent.CommandFinish && l.Text.StartsWith("Insert " + Entity, StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Level == LogLevel.Debug && l.Id.Id == (int)SpoTraceEvent.CommandFinish && l.Text.StartsWith("Query " + Entity, StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Id.Id == (int)SpoTraceEvent.FirstRow && l.Level == LogLevel.Trace);
        Assert.All(lines, l => Assert.Equal(l.Id.Name, ((SpoTraceEvent)l.Id.Id).ToString()));
        // Neither the value nor the connection string, whose file name carries the marker too.
        Assert.DoesNotContain(capture.Lines, l => l.Text.Contains(Marker, StringComparison.Ordinal));
        Assert.DoesNotContain(capture.Lines, l => l.Level >= LogLevel.Warning);
    }

    [Fact]
    public void AFailedStatementIsAnErrorThatNamesOnlyTheExceptionType()
    {
        using var db = new TempDatabase(Marker);
        var capture = new LogCapture();
        using var provider = Services(db, capture);
        var id = Guid.CreateVersion7();
        using (var space = provider.GetRequiredService<ISpoObjectSpaceFactory>().CreateObjectSpace())
        {
            space.CreateObject<HsNote>(id).Text = Marker;
            space.CommitChanges();
        }
        using (var space = provider.GetRequiredService<ISpoObjectSpaceFactory>().CreateObjectSpace())
        {
            space.CreateObject<HsNote>(id).Text = Marker; // the same key again: the insert fails
            Assert.ThrowsAny<Exception>(space.CommitChanges);
        }

        var error = Assert.Single(capture.Lines, l => l.Level == LogLevel.Error && l.Id.Id == (int)SpoTraceEvent.CommandFailed);
                Assert.StartsWith($"Insert {Entity} failed with ", error.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(capture.Lines, l => l.Text.Contains(Marker, StringComparison.Ordinal) || l.Text.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void WithLoggingOffNoMessageIsFormattedAndNoTraceCommandIsCreated()
    {
        using var db = new TempDatabase();
        var capture = new LogCapture(LogLevel.None);
        using var provider = Services(db, capture);

        CommitAndQuery(provider);
        using (var space = provider.GetRequiredService<ISpoObjectSpaceFactory>().CreateObjectSpace())
            space.CreateObject<HsNote>(); // discarded

        Assert.Equal(0, capture.Formatted);
        var sink = ((SpoObjectSpaceFactory)provider.GetRequiredService<ISpoObjectSpaceFactory>()).Layer(null).Model.Trace;
        Assert.NotNull(sink);
        Assert.Equal(0, sink.CommandsCreated);
    }

    [Fact]
    public void TheDefinitionsOwnTraceStillReceivesEveryEvent()
    {
        using var db = new TempDatabase();
        var own = new CountingTrace();
        var capture = new LogCapture();
        using (var provider = Services(db, capture, new SpoModelBuilder().AddModule<HostingModule>().UseTrace(own).Define()))
            CommitAndQuery(provider);

        Assert.True(own.Finished >= 2);
        Assert.Equal(own.Finished, capture.Lines.Count(l => l.Id.Id == (int)SpoTraceEvent.CommandFinish));
    }

    [Fact]
    public void WithoutALoggerFactoryTheDefinitionsTraceIsUsedAsItIs()
    {
        using var db = new TempDatabase();
        var own = new CountingTrace();
        using var provider = new ServiceCollection()
            .AddSpo(new SpoModelBuilder().AddModule<HostingModule>().UseTrace(own).Define(), o => (o.Database, o.ConnectionString) = ("sqlite", db.ConnectionString))
            .BuildServiceProvider();

        CommitAndQuery(provider);

        Assert.True(own.Finished >= 2);
        Assert.Null(((SpoObjectSpaceFactory)provider.GetRequiredService<ISpoObjectSpaceFactory>()).Layer(null).Options.Trace);
    }

    private sealed class CountingTrace : ISpoTrace
    {
        private int finished;

        public int Finished => Volatile.Read(ref finished);

        public bool IsActive => true;

        public void CommandStart(SpoTraceCommand command)
        {
        }

        public void FirstRow(SpoTraceCommand command)
        {
        }

        public void CommandFinish(SpoTraceCommand command) => Interlocked.Increment(ref finished);

        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception)
        {
        }

        public void Message(SpoTraceEvent id, string message)
        {
        }
    }
}
