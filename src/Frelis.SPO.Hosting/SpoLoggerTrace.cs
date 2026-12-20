using Microsoft.Extensions.Logging;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;

namespace Frelis.SPO.Hosting;

/// <summary>
/// Writes FrankenSPO's trace (P1.F5.9) to loggers when the container has an <see cref="ILoggerFactory"/> (cards P1.F9.3b, P1.F23.1).
/// The trace event numbers are the logger event ids and, with the names, are frozen by <c>EventIds.golden.txt</c>.
/// </summary>
/// <remarks>
/// <para>
/// Categories: <c>Frelis.SPO.Query</c> for reading statements (get, query, load), <c>Frelis.SPO.Command</c> for writing and raw
/// statements, <c>Frelis.SPO.Schema</c> for schema statements, <c>Frelis.SPO.Commit</c> for the commit summary and failure,
/// <c>Frelis.SPO.Security</c> for the security package's lines and <c>Frelis.SPO.Diagnostics</c> for the rest.
/// </para>
/// <para>
/// Levels: a statement's start and first row at <c>Trace</c>, its end at <c>Debug</c> (operation, entity, rows, time, the SQL
/// text with parameter markers, and the parameters' names and types), a commit at <c>Information</c>, a failed statement or commit at
/// <c>Error</c> (FrankenSPO's code, the phase and the exception type only: never the exception, which may carry a driver's text with
/// a value), the discarded changes of an ObjectSpace and a failed trace at <c>Warning</c>. No line carries a connection string, and a
/// parameter value only for a data layer that switched on <c>LogParameterValues</c>, already redacted (D-190).
/// </para>
/// <para>
/// The trace is active only while a logger takes <c>Error</c>, so with logging off a statement costs one check and allocates
/// nothing; each line checks its own level before it is formatted. The templates are structured-logging templates and stay in English.
/// </para>
/// </remarks>
internal sealed class SpoLoggerTrace : ISpoTrace
{
    /// <summary>The root of the logger categories.</summary>
    internal const string Category = "Frelis.SPO";

    internal const string CommandCategory = Category + ".Command";
    internal const string CommitCategory = Category + ".Commit";
    internal const string QueryCategory = Category + ".Query";
    internal const string SchemaCategory = Category + ".Schema";
    internal const string SecurityCategory = Category + ".Security";
    internal const string DiagnosticsCategory = Category + ".Diagnostics";

    private static readonly Action<ILogger, SpoTraceOperation, string?, Exception?> Started = LoggerMessage.Define<SpoTraceOperation, string?>(
        LogLevel.Trace, Id(SpoTraceEvent.CommandStart), "{Operation} {Entity} starts.");

    private static readonly Action<ILogger, SpoTraceOperation, string?, double, Exception?> FirstRowRead = LoggerMessage.Define<SpoTraceOperation, string?, double>(
        LogLevel.Trace, Id(SpoTraceEvent.FirstRow), "{Operation} {Entity}: first row after {ElapsedMs} ms.");

    private static readonly Action<ILogger, SpoTraceOperation, string?, int?, double, string, string, Exception?> Finished = LoggerMessage.Define<SpoTraceOperation, string?, int?, double, string, string>(
        LogLevel.Debug, Id(SpoTraceEvent.CommandFinish), "{Operation} {Entity}: {Rows} rows in {ElapsedMs} ms. {Sql} Parameters: {Parameters}");

    private static readonly Action<ILogger, SpoTraceOperation, string?, string, double, string, Exception?> Failed = LoggerMessage.Define<SpoTraceOperation, string?, string, double, string>(
        LogLevel.Error, Id(SpoTraceEvent.CommandFailed), "{Operation} {Entity} failed with {ExceptionType} after {ElapsedMs} ms. {Sql}");

    private static readonly Action<ILogger, int, int, int, int, int, double, Exception?> Committed = LoggerMessage.Define<int, int, int, int, int, double>(
        LogLevel.Information, Id(SpoTraceEvent.CommitFinished), "Commit wrote {Inserted} inserted, {Updated} updated, {Deleted} deleted, {Restored} restored, {Purged} purged in {ElapsedMs} ms.");

    private static readonly Action<ILogger, SpoCommitPhase?, string?, string?, double, Exception?> CommitBroke = LoggerMessage.Define<SpoCommitPhase?, string?, string?, double>(
        LogLevel.Error, Id(SpoTraceEvent.CommitFailed), "Commit failed in phase {Phase} with {ErrorCode} ({ExceptionType}) after {ElapsedMs} ms; nothing was committed unless the code is SPO1014.");

    private static readonly Action<ILogger, string, Exception?> TraceBroke = LoggerMessage.Define<string>(
        LogLevel.Warning, Id(SpoTraceEvent.TraceFailed), "A trace of FrankenSPO threw {ExceptionType}; the database call was not affected.");

    private readonly ILogger command;
    private readonly ILogger commit;
    private readonly ILogger query;
    private readonly ILogger schema;
    private readonly ILogger security;
    private readonly ILogger diagnostics;

    public SpoLoggerTrace(ILoggerFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        command = factory.CreateLogger(CommandCategory);
        commit = factory.CreateLogger(CommitCategory);
        query = factory.CreateLogger(QueryCategory);
        schema = factory.CreateLogger(SchemaCategory);
        security = factory.CreateLogger(SecurityCategory);
        diagnostics = factory.CreateLogger(DiagnosticsCategory);
    }

    public bool IsActive => command.IsEnabled(LogLevel.Error) || commit.IsEnabled(LogLevel.Error) || query.IsEnabled(LogLevel.Error)
        || schema.IsEnabled(LogLevel.Error) || security.IsEnabled(LogLevel.Error) || diagnostics.IsEnabled(LogLevel.Error);

    public void CommandStart(SpoTraceCommand statement)
    {
        var logger = For(statement);
        if (logger.IsEnabled(LogLevel.Trace))
            Started(logger, statement.Operation, statement.Entity, null);
    }

    public void FirstRow(SpoTraceCommand statement)
    {
        var logger = For(statement);
        if (logger.IsEnabled(LogLevel.Trace))
            FirstRowRead(logger, statement.Operation, statement.Entity, statement.Elapsed.TotalMilliseconds, null);
    }

    public void CommandFinish(SpoTraceCommand statement)
    {
        var logger = For(statement);
        if (logger.IsEnabled(LogLevel.Debug))
            Finished(logger, statement.Operation, statement.Entity, statement.Rows, statement.Elapsed.TotalMilliseconds, statement.Sql, ParametersOf(statement), null);
    }

    public void Error(SpoTraceEvent id, SpoTraceCommand? statement, Type exception)
    {
        // The exception's name only: its message may quote a value.
        if (id == SpoTraceEvent.CommandFailed && statement is not null)
        {
            var logger = For(statement);
            if (logger.IsEnabled(LogLevel.Error))
                Failed(logger, statement.Operation, statement.Entity, exception.Name, statement.Elapsed.TotalMilliseconds, statement.Sql, null);
        }
        else if (diagnostics.IsEnabled(LogLevel.Warning))
            TraceBroke(diagnostics, exception.Name, null);
    }

    public void Commit(SpoTraceEvent id, SpoTraceCommit summary)
    {
        if (id == SpoTraceEvent.CommitFinished)
        {
            if (commit.IsEnabled(LogLevel.Information))
                Committed(commit, summary.Inserted, summary.Updated, summary.Deleted, summary.Restored, summary.Purged, summary.Elapsed.TotalMilliseconds, null);
        }
        else if (commit.IsEnabled(LogLevel.Error))
            CommitBroke(commit, summary.FailedPhase, summary.ErrorCode, summary.ExceptionType?.Name, summary.Elapsed.TotalMilliseconds, null);
    }

    public void Message(SpoTraceEvent id, string message)
    {
        var level = id is SpoTraceEvent.ChangesDiscarded or SpoTraceEvent.TenantKeysUnprotected or SpoTraceEvent.RepeatedStatement or SpoTraceEvent.SlowStatement or SpoTraceEvent.ParameterValuesLogged or SpoTraceEvent.RetryAttempt or SpoTraceEvent.ColumnDefaultDiffers or SpoTraceEvent.SecurityChangeSinkFailed ? LogLevel.Warning : LogLevel.Information;
        var logger = id is SpoTraceEvent.SecurityRoleUnknown or SpoTraceEvent.SecurityRuleBroken or SpoTraceEvent.SecurityChangeSinkFailed or SpoTraceEvent.TenantKeysUnprotected ? security : diagnostics;
        if (!logger.IsEnabled(level))
            return;
        // The line is already readable, in the current UI culture, and names counts and entity classes only.
        logger.Log(level, Id(id), message, null, static (text, _) => text);
    }

    private ILogger For(SpoTraceCommand statement) => statement.Operation switch
    {
        SpoTraceOperation.Get or SpoTraceOperation.Query or SpoTraceOperation.Load => query,
        SpoTraceOperation.Schema => schema,
        _ => command,
    };

    // Names and types of the parameters, and the redacted value only for a layer that switched values on (card P1.F23.4); built only when the Debug line is wanted.
    private static string ParametersOf(SpoTraceCommand statement)
    {
        if (statement.Parameters.Count == 0)
            return "none";
        var text = new System.Text.StringBuilder();
        foreach (var parameter in statement.Parameters)
        {
            text.Append(text.Length == 0 ? "" : ", ").Append(parameter.Name).Append(':').Append(parameter.Type?.Name ?? "NULL");
            if (parameter.Value is { } value)
                text.Append('=').Append(value);
        }
        return text.ToString();
    }

    private static EventId Id(SpoTraceEvent id) => new((int)id, id.ToString());
}
