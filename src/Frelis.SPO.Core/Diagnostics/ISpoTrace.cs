namespace Frelis.SPO.Core.Diagnostics;

/// <summary>
/// Receives what FrankenSPO does on the database: each statement with its operation, entity, SQL text, parameter names and types,
/// rows and time, and a few lines about an ObjectSpace (D-105). Registered with <see cref="Model.SpoModelBuilder.UseTrace"/>.
/// </summary>
/// <remarks>
/// <para>Experimental. The final list of events, and an adapter to the host's logger, come in later steps.</para>
/// <para><b>No event carries a value</b>: not a parameter value, not a key, not a property value, and not the text of a database
/// error (which may quote one). The SQL text holds parameter markers only. The one exception is a data layer that switched on
/// <c>LogParameterValues</c>: then <see cref="SpoTraceParameter.Value"/> carries each value, redacted by the rule of D-190.</para>
/// <para>One trace serves every ObjectSpace of the model, so an implementation must be safe to call from several threads. It is
/// called on the thread that runs the statement and should return quickly.</para>
/// <para>An exception thrown by an implementation never changes the result of the database call: it is swallowed, and its type is
/// reported once, through <see cref="Error"/> with <see cref="SpoTraceEvent.TraceFailed"/>, on the next call.</para>
/// <para>Not traced in this version: transaction statements (begin, commit, rollback, savepoints), the catalog reads of the schema
/// check, and migrations. Of the schema statements, the ones that create tables are traced.</para>
/// </remarks>
public interface ISpoTrace
{
    /// <summary>
    /// Whether events are wanted now. Read once per statement; while it is false a statement costs this one check and nothing is
    /// allocated for the trace.
    /// </summary>
    bool IsActive { get; }

    /// <summary>A statement is about to be sent (<see cref="SpoTraceEvent.CommandStart"/>).</summary>
    /// <param name="command">The statement; the same instance is passed to the later events of this statement.</param>
    void CommandStart(SpoTraceCommand command);

    /// <summary>The first row of a reading statement arrived (<see cref="SpoTraceEvent.FirstRow"/>); not raised when it returns no row.</summary>
    /// <param name="command">The statement; <see cref="SpoTraceCommand.Elapsed"/> is the time to the first row.</param>
    void FirstRow(SpoTraceCommand command);

    /// <summary>A statement ended without an error (<see cref="SpoTraceEvent.CommandFinish"/>).</summary>
    /// <param name="command">The statement, with <see cref="SpoTraceCommand.Rows"/> and the whole <see cref="SpoTraceCommand.Elapsed"/> time.</param>
    void CommandFinish(SpoTraceCommand command);

    /// <summary>A statement failed (<see cref="SpoTraceEvent.CommandFailed"/>), or the trace itself threw earlier (<see cref="SpoTraceEvent.TraceFailed"/>).</summary>
    /// <param name="id">Which of the two happened.</param>
    /// <param name="command">The failed statement; null for <see cref="SpoTraceEvent.TraceFailed"/>.</param>
    /// <param name="exception">The type of the exception. The exception itself is not passed: its text may quote a value.</param>
    void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception);

    /// <summary>A commit ended: <see cref="SpoTraceEvent.CommitFinished"/> or <see cref="SpoTraceEvent.CommitFailed"/> (card P1.F23.1).</summary>
    /// <param name="id">Which of the two happened.</param>
    /// <param name="commit">Counts per operation, the duration and, for a failure, the phase, the error code and the exception type.</param>
    /// <remarks>An implementation that predates this member ignores commits. Never carries a key or a value.</remarks>
    void Commit(SpoTraceEvent id, SpoTraceCommit commit)
    {
    }

    /// <summary>A line that is not about one statement, such as <see cref="SpoTraceEvent.ChangesDiscarded"/>.</summary>
    /// <param name="id">The event.</param>
    /// <param name="message">The readable line, in the current UI culture. It names counts and entity classes, never keys or values.</param>
    void Message(SpoTraceEvent id, string message);
}
