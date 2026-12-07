using System.Data.Common;
using System.Diagnostics;

namespace Frelis.SPO.Core.Diagnostics;

/// <summary>One statement as <see cref="ISpoTrace"/> sees it. One instance per execution, passed to each event of that execution.</summary>
/// <remarks>Experimental. It holds no parameter value, key or property value (D-105) unless the data layer switched parameter values on, and then only the redacted text of <see cref="SpoTraceParameter.Value"/>; the SQL text has parameter markers only.</remarks>
public sealed class SpoTraceCommand
{
    private readonly SpoTraceScope scope;
    private readonly long started;

    // Card P1.F23.2: whether a trace listens (otherwise the command only feeds spans), the statement's own span and the operation span above it.
    private readonly bool traced;
    private readonly Activity? span;
    private readonly Activity? operation;

    internal SpoTraceCommand(SpoTraceScope scope, SpoTraceOperation operation, string? entity, string sql, SpoTraceParameter[] parameters,
        bool traced = true, Activity? span = null, Activity? operationSpan = null)
    {
        this.scope = scope;
        this.traced = traced;
        this.span = span;
        this.operation = operationSpan;
        Operation = operation;
        Entity = entity;
        Sql = sql;
        Parameters = parameters;
        started = scope.Sink.Clock.GetTimestamp();
    }

    /// <summary>What the ObjectSpace was doing.</summary>
    public SpoTraceOperation Operation { get; }

    /// <summary>The namespace-qualified class name of the entity the statement is for; null for a schema statement.</summary>
    public string? Entity { get; }

    /// <summary>The SQL text as sent, with parameter markers.</summary>
    public string Sql { get; }

    /// <summary>The parameters in the order they were bound: names and types, and values only where the data layer switched them on.</summary>
    public IReadOnlyList<SpoTraceParameter> Parameters { get; }

    /// <summary>
    /// Whether the statement cache had this statement, or the translated plan of its query (true: a hit; false: a miss); null when nothing was
    /// looked up for it, as for a statement that cannot be cached.
    /// </summary>
    public bool? CacheHit { get; internal init; }

    /// <summary>The rows read, or the rows a writing statement affected; null until the statement finished.</summary>
    public int? Rows { get; private set; }

    /// <summary>The time since the statement was sent, taken when the event was raised: zero at the start, the whole time at the finish.</summary>
    public TimeSpan Elapsed { get; private set; }

    /// <summary>The first row arrived.</summary>
    internal void FirstRow()
    {
        Elapsed = scope.Sink.Clock.GetElapsedTime(started);
        if (traced)
            scope.Sink.FirstRow(this);
    }

    /// <summary>The statement ended without an error.</summary>
    internal void Finish(int rows)
    {
        Rows = rows;
        Elapsed = scope.Sink.Clock.GetElapsedTime(started);
        if (traced)
        {
            scope.Sink.CommandFinish(this);
            if (scope.Sink.SlowStatementThreshold is { Ticks: > 0 } limit && Elapsed >= limit)
                scope.Sink.NoteSlow(this);
        }
        SpoMetrics.RecordStatement(scope.ProviderName, scope.DataLayer, Operation, Entity, Elapsed);
        if (span is not null)
        {
            SpoActivities.AddRows(span, rows);
            span.Dispose();
        }
        SpoActivities.AddRows(operation, rows);
    }

    /// <summary>
    /// Reports a failed statement. Always false, so that it runs as an exception filter: the exception passes on untouched, with its
    /// stack, and a statement without a trace pays one null check.
    /// </summary>
    internal static bool Failed(SpoTraceCommand? command, Exception exception)
    {
        if (command is not null)
        {
            command.Elapsed = command.scope.Sink.Clock.GetElapsedTime(command.started);
            if (command.traced)
                command.scope.Sink.Error(SpoTraceEvent.CommandFailed, command, exception.GetType());
            if (command.span is not null)
            {
                SpoActivities.Fail(command.span, exception);
                command.span.Dispose();
            }
            SpoActivities.Fail(command.operation, exception, recordEvent: false); // the call that owns the span records the exception once, with FrankenSPO's code
        }
        return false;
    }

    internal static SpoTraceParameter[] ParametersOf(DbCommand command, string[]? values = null)
    {
        var source = command.Parameters;
        if (source.Count == 0)
            return [];
        var parameters = new SpoTraceParameter[source.Count];
        for (var i = 0; i < parameters.Length; i++)
        {
            var parameter = source[i];
            // Only the type is read from the value here; a shown value was redacted before (card P1.F23.4).
            var value = parameter.Value;
            parameters[i] = new SpoTraceParameter(parameter.ParameterName, value is null or DBNull ? null : value.GetType()) { Value = values?[i] };
        }
        return parameters;
    }
}
