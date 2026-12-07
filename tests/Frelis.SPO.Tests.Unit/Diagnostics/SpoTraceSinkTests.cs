using Frelis.SPO.Core.Diagnostics;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Diagnostics;

/// <summary>The guard between the database calls and the application's trace (card P1.F5.9).</summary>
public sealed class SpoTraceSinkTests
{
    private sealed class ScriptedTrace : ISpoTrace
    {
        public List<string> Calls { get; } = [];

        public bool Active { get; set; } = true;

        public Func<string, Exception?>? Fail { get; set; }

        public bool IsActive
        {
            get
            {
                Throw("IsActive");
                return Active;
            }
        }

        public void CommandStart(SpoTraceCommand command) => Record("CommandStart");

        public void FirstRow(SpoTraceCommand command) => Record("FirstRow");

        public void CommandFinish(SpoTraceCommand command) => Record($"CommandFinish rows={command.Rows}");

        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception) =>
            Record($"Error {id} {(command is null ? "-" : command.Operation.ToString())} {exception.Name}");

        public void Message(SpoTraceEvent id, string message) => Record($"Message {id} {message}");

        private void Record(string call)
        {
            Throw(call.Split(' ')[0]);
            Calls.Add(call);
        }

        private void Throw(string member)
        {
            if (Fail?.Invoke(member) is { } exception)
                throw exception;
        }
    }

    private static (SpoTraceSink Sink, SpoTraceScope Scope, ScriptedTrace Trace) New()
    {
        var trace = new ScriptedTrace();
        var sink = new SpoTraceSink(trace);
        return (sink, new SpoTraceScope(sink), trace);
    }

    private static SpoTraceCommand Command(SpoTraceScope scope) =>
        new(scope, SpoTraceOperation.Insert, "App.Customer", "INSERT INTO t (a) VALUES ($p0)", [new SpoTraceParameter("$p0", typeof(string))]);

    [Fact]
    public void EventsReachTheTraceInOrderWithRowsAndTime()
    {
        var (sink, scope, trace) = New();
        var command = Command(scope);

        sink.CommandStart(command);
        Assert.Null(command.Rows);
        Assert.Equal(TimeSpan.Zero, command.Elapsed);
        command.FirstRow();
        var atFirstRow = command.Elapsed;
        command.Finish(3);

        Assert.Equal(["CommandStart", "FirstRow", "CommandFinish rows=3"], trace.Calls);
        Assert.Equal(3, command.Rows);
        Assert.True(atFirstRow > TimeSpan.Zero);
        Assert.True(command.Elapsed >= atFirstRow);
        Assert.Equal("App.Customer", command.Entity);
        Assert.Equal(new SpoTraceParameter("$p0", typeof(string)), Assert.Single(command.Parameters));
    }

    [Fact]
    public void AFailedCommandIsReportedByTypeAndTheFilterNeverCatches()
    {
        var (_, scope, trace) = New();
        var command = Command(scope);

        Assert.False(SpoTraceCommand.Failed(command, new TimeoutException("the text may quote a value")));
        Assert.False(SpoTraceCommand.Failed(null, new TimeoutException()));

        Assert.Equal(["Error CommandFailed Insert TimeoutException"], trace.Calls);
        Assert.Null(command.Rows);
    }

    [Theory]
    [InlineData("CommandStart")]
    [InlineData("FirstRow")]
    [InlineData("CommandFinish")]
    [InlineData("Message")]
    public void AnExceptionOfTheTraceIsSwallowedAndReportedOnceOnTheNextCall(string member)
    {
        var (sink, scope, trace) = New();
        trace.Fail = m => m == member ? new FormatException("trace bug") : null;
        var command = Command(scope);

        // None of these throws, whichever member fails.
        sink.CommandStart(command);
        command.FirstRow();
        command.Finish(1);
        SpoTraceCommand.Failed(command, new TimeoutException());
        sink.Message(SpoTraceEvent.ChangesDiscarded, "line");

        trace.Fail = null;
        sink.Message(SpoTraceEvent.ChangesDiscarded, "after");
        sink.Message(SpoTraceEvent.ChangesDiscarded, "again");

        var reports = trace.Calls.Where(c => c.StartsWith("Error TraceFailed", StringComparison.Ordinal)).ToList();
        Assert.All(reports, r => Assert.Equal("Error TraceFailed - FormatException", r));
        // Each failure was reported on the call after it; none is reported twice, and once the trace works again nothing more comes.
        Assert.NotEmpty(reports);
        Assert.Equal("Message ChangesDiscarded again", trace.Calls[^1]);
        Assert.Equal("Message ChangesDiscarded after", trace.Calls[^2]);
        Assert.DoesNotContain(trace.Calls, c => c.StartsWith(member, StringComparison.Ordinal) && !c.StartsWith("Error TraceFailed", StringComparison.Ordinal)
            && c is not ("Message ChangesDiscarded after" or "Message ChangesDiscarded again"));
    }

    [Fact]
    public void ATraceWhoseErrorMemberFailsLosesTheReportAndNothingElse()
    {
        var (sink, scope, trace) = New();
        trace.Fail = m => m == "Error" ? new FormatException("trace bug") : null;
        var command = Command(scope);

        // The failed-command report throws; so does the report of that failure. Neither reaches the caller.
        sink.CommandStart(command);
        Assert.False(SpoTraceCommand.Failed(command, new TimeoutException()));
        sink.Message(SpoTraceEvent.ChangesDiscarded, "line");

        trace.Fail = null;
        sink.Message(SpoTraceEvent.ChangesDiscarded, "after");

        Assert.Equal(["CommandStart", "Message ChangesDiscarded line", "Message ChangesDiscarded after"], trace.Calls);
    }

    [Fact]
    public void OnlyTheFirstFailureIsKeptUntilItIsReported()
    {
        var (sink, scope, trace) = New();
        var failures = new Queue<Exception>([new FormatException(), new TimeoutException()]);
        // Everything fails, also the report of the failure: two failures in a row, nothing reported yet.
        trace.Fail = _ => failures.Count > 0 ? failures.Dequeue() : null;
        var command = Command(scope);

        sink.CommandStart(command); // fails with FormatException: kept
        sink.CommandStart(command); // the report of it fails with TimeoutException: dropped; then CommandStart goes through

        sink.Message(SpoTraceEvent.ChangesDiscarded, "line");

        Assert.Equal(["CommandStart", "Message ChangesDiscarded line"], trace.Calls);
    }

    [Fact]
    public void AThrowingIsActiveCountsAsNotActiveAndIsReported()
    {
        var (sink, scope, trace) = New();
        trace.Fail = m => m == "IsActive" ? new InvalidOperationException() : null;

        Assert.False(sink.IsActive);
        Assert.False(scope.IsActive);

        trace.Fail = null;
        Assert.True(sink.IsActive);
        sink.Message(SpoTraceEvent.ChangesDiscarded, "line");

        Assert.Equal(["Error TraceFailed - InvalidOperationException", "Message ChangesDiscarded line"], trace.Calls);
    }

    [Fact]
    public void WhileNotActiveAStatementStartsNoCommandAndAllocatesNothing()
    {
        var (sink, scope, trace) = New();
        trace.Active = false;
        scope.Set(SpoTraceOperation.Get, "App.Customer");
        // Safe: an inactive scope returns before it looks at the command, which is what this test proves.
        System.Data.Common.DbCommand command = null!;
        Assert.Null(scope.Start(command)); // warm up

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
        {
            // Everything the ObjectSpace and a provider do for the trace per statement: name the operation, then ask for a command.
            scope.Set(i % 2 == 0 ? SpoTraceOperation.Get : SpoTraceOperation.Update, "App.Customer");
            _ = scope.Start(command);
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Exact, and free of any database driver: this is the check that would catch a per-statement allocation while the trace is off.
        Assert.Equal(0, allocated);
        Assert.Equal(0, sink.CommandsCreated);
        Assert.Empty(trace.Calls);
    }
}
