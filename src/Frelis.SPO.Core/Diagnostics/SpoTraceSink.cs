namespace Frelis.SPO.Core.Diagnostics;

/// <summary>
/// The model's trace behind a guard: an exception of the implementation never reaches the database call. The type of the first one is
/// kept and reported once through <see cref="ISpoTrace.Error"/> on the next call (P1.F5.9).
/// </summary>
/// <remarks>Shared by every ObjectSpace of the model, so the kept failure is exchanged atomically.</remarks>
internal sealed class SpoTraceSink(ISpoTrace trace, bool logRuntimeSqlText = false, int repeatedStatementThreshold = SpoTraceSink.DefaultRepeatedStatementThreshold,
    TimeSpan? slowStatementThreshold = null, TimeProvider? clock = null)
{
    /// <summary>The default of the slow-statement warning (card P1.F23.3): a statement that took this long or longer is warned about; zero is off.</summary>
    internal static readonly TimeSpan DefaultSlowStatementThreshold = TimeSpan.FromSeconds(1);

    private const int MaxSlowShapes = 1_024;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> slowRuns = new(StringComparer.Ordinal);

    /// <summary>The layer's slow-statement threshold; zero switches the warning off.</summary>
    public TimeSpan SlowStatementThreshold => slowStatementThreshold ?? DefaultSlowStatementThreshold;

    /// <summary>The clock statements are timed with; a test hands in its own.</summary>
    public TimeProvider Clock => clock ?? TimeProvider.System;

    /// <summary>
    /// Warns once about a slow statement: the first run of its text, then every tenth, so one bad query cannot flood the log. Nothing is sent when no
    /// trace listens. The text is the statement's with parameter markers (a string statement's text is withheld before it gets here).
    /// </summary>
    public void NoteSlow(SpoTraceCommand command)
    {
        if (!IsActive)
            return;
        if (slowRuns.Count >= MaxSlowShapes)
            slowRuns.Clear();
        var runs = slowRuns.AddOrUpdate(command.Sql, 1, static (_, before) => before + 1);
        if (runs != 1 && runs % 10 != 0)
            return;
        Message(SpoTraceEvent.SlowStatement, Resources.CoreMessages.TraceSlowStatement(command.Elapsed.TotalSeconds, SlowStatementThreshold.TotalSeconds,
            command.Operation.ToString(), command.Entity ?? string.Empty, command.Sql));
    }

    /// <summary>The default of the repeated-statement warning (card P1.F5e.3): a statement that ran more often than this in one ObjectSpace is reported once.</summary>
    internal const int DefaultRepeatedStatementThreshold = 10;

    /// <summary>How often one ObjectSpace may run the same reading statement before it is reported; 0 switches the warning off.</summary>
    public int RepeatedStatementThreshold => repeatedStatementThreshold;

    private Type? failure;
    private long commandsCreated;

    /// <summary>
    /// How many command events were created for this model's trace; for the tests, which prove with it that a trace that is not
    /// active creates none, without measuring the bytes a database driver allocates.
    /// </summary>
    public long CommandsCreated => Interlocked.Read(ref commandsCreated);

    /// <summary>Counts one created command event; only reached while the trace is active.</summary>
    public void CountCommand() => Interlocked.Increment(ref commandsCreated);

    /// <summary>Whether the text of a raw <c>string</c> statement may be shown (<c>LogRuntimeSqlText</c>).</summary>
    public bool LogRuntimeSqlText => logRuntimeSqlText;

    public bool IsActive
    {
        get
        {
            try
            {
                return trace.IsActive;
            }
            catch (Exception ex)
            {
                Keep(ex);
                return false;
            }
        }
    }

    public void CommandStart(SpoTraceCommand command)
    {
        ReportFailure();
        try
        {
            trace.CommandStart(command);
        }
        catch (Exception ex)
        {
            Keep(ex);
        }
    }

    public void FirstRow(SpoTraceCommand command)
    {
        ReportFailure();
        try
        {
            trace.FirstRow(command);
        }
        catch (Exception ex)
        {
            Keep(ex);
        }
    }

    public void CommandFinish(SpoTraceCommand command)
    {
        ReportFailure();
        try
        {
            trace.CommandFinish(command);
        }
        catch (Exception ex)
        {
            Keep(ex);
        }
    }

    public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception)
    {
        ReportFailure();
        try
        {
            trace.Error(id, command, exception);
        }
        catch (Exception ex)
        {
            Keep(ex);
        }
    }

    public void Commit(SpoTraceEvent id, SpoTraceCommit commit)
    {
        ReportFailure();
        try
        {
            trace.Commit(id, commit);
        }
        catch (Exception ex)
        {
            Keep(ex);
        }
    }

    public void Message(SpoTraceEvent id, string message)
    {
        ReportFailure();
        try
        {
            trace.Message(id, message);
        }
        catch (Exception ex)
        {
            Keep(ex);
        }
    }

    // The first failure wins until it is reported; later ones in between are dropped (reported once).
    private void Keep(Exception ex) => Interlocked.CompareExchange(ref failure, ex.GetType(), null);

    private void ReportFailure()
    {
        if (Volatile.Read(ref failure) is null)
            return;
        if (Interlocked.Exchange(ref failure, null) is not { } kept)
            return;
        try
        {
            trace.Error(SpoTraceEvent.TraceFailed, null, kept);
        }
        catch (Exception)
        {
            // A trace that also fails to take its own failure report has nowhere else to be told; the database call goes on.
        }
    }
}
