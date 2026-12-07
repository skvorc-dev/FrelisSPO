using System.Data.Common;
using System.Diagnostics;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Diagnostics;

/// <summary>
/// The trace of one connection: the model's sink plus what the ObjectSpace is doing right now. Core sets the operation and the entity
/// before each statement; the provider, which knows the SQL text and the parameters, starts the command event (P1.F5.9).
/// </summary>
/// <remarks>Not thread-safe, like the ObjectSpace and the connection it belongs to.</remarks>
internal sealed class SpoTraceScope(SpoTraceSink sink, string providerName = "", bool statementSpans = false, string? dataLayer = null, ValueRedaction? values = null)
{
    /// <summary>The provider's name, for the tags of spans and metrics.</summary>
    public string ProviderName => providerName;

    /// <summary>The name of the data layer, or null for the default layer.</summary>
    public string? DataLayer => dataLayer;

    public SpoTraceSink Sink => sink;

    public SpoTraceOperation Operation { get; private set; }

    public string? Entity { get; private set; }

    public bool IsActive => sink.IsActive;

    /// <summary>Whether anything that shows statement text is on (a trace, or statement spans), so a string statement's text must be withheld first.</summary>
    public bool NeedsRuntimeSqlHash => sink.IsActive || statementSpans;

    // Set for a raw statement built from a string (card P1.F23.1): the trace gets this line in place of its text.
    private string? withheldSql;

    // Card P1.F6.11: what the statement cache said for the next statement, or null when nothing was looked up for it; taken by Start and
    // forgotten at the start of every call. A lookup comes before or behind Set, so Set leaves it.
    private bool? cacheHit;

    public void NoteCache(bool hit) => cacheHit = hit;

    public void ForgetCache() => cacheHit = null;

    // Card P1.F5e.3: what the next statement is for, when the ObjectSpace knows it; reset by every Set.
    private StatementCause? cause;

    // The count of the reading statements of this ObjectSpace; created on the first one, and only while a trace is active.
    private RepeatedStatementWatch? watch;

    public void Set(SpoTraceOperation operation, string? entity, StatementCause? cause = null)
    {
        Operation = operation;
        Entity = entity;
        withheldSql = null;
        this.cause = cause;
    }

    /// <summary>
    /// A raw statement the application built as a string: its text may hold values, so unless the layer opted in with
    /// <c>LogRuntimeSqlText</c> the trace sees its hash and length only. The hash is the one the unfiltered-raw event names.
    /// </summary>
    public void SetRuntimeSql(string hash, int length)
    {
        Set(SpoTraceOperation.Raw, "raw");
        if (!sink.LogRuntimeSqlText)
            withheldSql = $"[runtime SQL text withheld: hash {hash}, {length} characters]";
    }

    /// <summary>Raises the start event of a statement. Null when the trace is not active: every later step is then one null check.</summary>
    public SpoTraceCommand? Start(DbCommand command)
    {
        var cached = cacheHit;
        cacheHit = null;
        var tracing = sink.IsActive;
        // Card P1.F23.2: while a listener samples the span source the statement feeds the operation span (the database name, a failure) and, when the layer asks, its own span.
        Activity? operation = null, span = null;
        if (SpoActivities.Source.HasListeners())
        {
            operation = SpoActivities.CurrentOperation();
            if (operation is { IsAllDataRequested: true } && operation.GetTagItem(SpoActivities.DbNamespace) is null && SpoActivities.NamespaceOf(providerName, command) is { } database)
                operation.SetTag(SpoActivities.DbNamespace, database);
            if (statementSpans)
                span = SpoActivities.StartStatement(Operation, Entity, withheldSql ?? command.CommandText, providerName, command);
        }
        if (!tracing && span is null && operation is null && !SpoMetrics.TimesStatements)
            return null;
        // Card P1.F23.4: values are described only for a layer that switched them on, and only when an event or a span will carry them.
        var shown = values is not null && (tracing || span is { IsAllDataRequested: true }) ? values.Describe(Operation, Entity, command) : null;
        if (shown is not null)
            SpoActivities.AddParameters(span, command, shown);
        var traced = new SpoTraceCommand(this, Operation, Entity, withheldSql ?? command.CommandText, tracing ? SpoTraceCommand.ParametersOf(command, shown) : [], tracing, span, operation) { CacheHit = cached };
        if (!tracing)
            return traced;
        sink.CountCommand();
        sink.CommandStart(traced);
        if (sink.RepeatedStatementThreshold > 0 && Operation is SpoTraceOperation.Get or SpoTraceOperation.Query or SpoTraceOperation.Load)
            NoteRepeated(traced);
        return traced;
    }

    // Card P1.F5e.3: a statement that ran more often than the threshold in this ObjectSpace is said once. A warning only: it changes nothing of the call.
    private void NoteRepeated(SpoTraceCommand command)
    {
        watch ??= new RepeatedStatementWatch(sink.RepeatedStatementThreshold);
        if (watch.Note(command.Sql, out var count))
            sink.Message(SpoTraceEvent.RepeatedStatement, CoreMessages.TraceRepeatedStatement(count, sink.RepeatedStatementThreshold, Operation.ToString(), Entity ?? string.Empty, command.Sql, cause));
    }

    /// <summary>The start event of a schema statement, which belongs to no entity.</summary>
    public SpoTraceCommand? StartSchema(DbCommand command)
    {
        Set(SpoTraceOperation.Schema, null);
        return Start(command);
    }
}
