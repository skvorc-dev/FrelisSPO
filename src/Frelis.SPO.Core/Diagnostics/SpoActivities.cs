using System.Data.Common;
using System.Diagnostics;
using System.Reflection;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Diagnostics;

/// <summary>
/// The spans FrankenSPO emits (card P1.F23.2, D-120): one <see cref="ActivitySource"/> named <see cref="SourceName"/>, an operation span for each call that
/// touches the database (<c>spo.commit</c>, <c>spo.query</c>, <c>spo.load</c>, <c>spo.get</c>, <c>spo.migrate</c>, <c>spo.bulk</c>, <c>spo.raw</c>) and, where the
/// data layer asks for them, a <c>spo.statement</c> span for each statement. Add the source to a tracer with <c>AddSource(SpoActivities.SourceName)</c>.
/// </summary>
/// <remarks>
/// Tags follow the OpenTelemetry database conventions where one exists (<c>db.system.name</c>, <c>db.namespace</c> for a server database and never for a SQLite
/// file, <c>db.operation.name</c>, <c>db.collection.name</c>, <c>db.query.text</c>) and add FrankenSPO's own (<c>spo.entity</c>, <c>spo.rows</c>,
/// <c>spo.objects.inserted</c>, <c>spo.objects.updated</c>, <c>spo.objects.deleted</c>, <c>spo.datalayer</c>). A failed span has the error status and
/// <c>error.type</c> set to FrankenSPO's error code (or the exception's type name when it has none); an exception is recorded by its type and code only, never
/// its message, which could hold a value. No connection string or file path is ever a tag, and a parameter value only on a statement span of a layer that switched parameter values on (<c>db.query.parameter.&lt;name&gt;</c>, redacted by the rule of D-190). Nothing is created while no listener samples the source.
/// Experimental (D-64).
/// </remarks>
public static class SpoActivities
{
    /// <summary>The name of the <see cref="ActivitySource"/>.</summary>
    public const string SourceName = "Frelis.SPO";

    internal const string Commit = "spo.commit";
    internal const string Query = "spo.query";
    internal const string Load = "spo.load";
    internal const string Get = "spo.get";
    internal const string Migrate = "spo.migrate";
    internal const string Bulk = "spo.bulk";
    internal const string Raw = "spo.raw";
    internal const string Statement = "spo.statement";

    internal const string DbSystemName = "db.system.name";
    internal const string DbNamespace = "db.namespace";
    internal const string DbOperationName = "db.operation.name";
    internal const string DbCollectionName = "db.collection.name";
    internal const string DbQueryText = "db.query.text";

    /// <summary>The prefix of the tag of one parameter value (card P1.F23.4): only for a layer that switched parameter values on.</summary>
    internal const string DbQueryParameter = "db.query.parameter.";
    internal const string SpoEntity = "spo.entity";
    internal const string SpoRows = "spo.rows";
    internal const string SpoObjectsInserted = "spo.objects.inserted";
    internal const string SpoObjectsUpdated = "spo.objects.updated";
    internal const string SpoObjectsDeleted = "spo.objects.deleted";
    internal const string SpoDataLayer = "spo.datalayer";
    internal const string ErrorType = "error.type";
    internal const string ExceptionEvent = "exception";
    internal const string RetryEvent = "spo.retry";
    internal const string ExceptionType = "exception.type";
    internal const string SpoErrorCodeTag = "spo.error.code";

    /// <summary>The span names, in the order of the golden list.</summary>
    internal static readonly IReadOnlyList<string> SpanNames = [Commit, Query, Load, Get, Migrate, Bulk, Raw, Statement];

    /// <summary>The tag and event names, in the order of the golden list.</summary>
    internal static readonly IReadOnlyList<string> TagNames =
    [
        DbSystemName, DbNamespace, DbOperationName, DbCollectionName, DbQueryText, SpoEntity, SpoRows, SpoObjectsInserted, SpoObjectsUpdated, SpoObjectsDeleted,
        SpoDataLayer, ErrorType, ExceptionEvent, ExceptionType, SpoErrorCodeTag, DbQueryParameter, RetryEvent,
    ];

    internal static readonly ActivitySource Source = new(SourceName, typeof(SpoActivities).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    // The sink of a scope that exists only for spans: it is never active, so no event reaches a trace.
    internal static readonly SpoTraceSink InactiveSink = new(new SilentTrace());

    private sealed class SilentTrace : ISpoTrace
    {
        public bool IsActive => false;

        public void CommandStart(SpoTraceCommand command)
        {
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
        }
    }

    /// <summary>The operation span a call of an ObjectSpace belongs to, or null when the call is not one that touches the database.</summary>
    internal static string? SpanOf(string call) => call switch
    {
        "CommitChanges" => Commit,
        "Query" or "AsEnumerable" or "AsAsyncEnumerable" or "FindObject" => Query,
        "Load" or "LoadDelayed" => Load,
        "GetObjectByKey" or "GetObjectsByKey" or "GetForUpdate" => Get,
        "ExecuteUpdate" or "ExecuteDelete" => Bulk,
        "ExecuteSql" or "SqlQuery" => Raw,
        _ => null,
    };

    internal static string SystemOf(string providerName) => providerName switch
    {
        "SQLite" => "sqlite",
        "PostgreSQL" => "postgresql",
        "SQL Server" => "microsoft.sql_server",
        _ => providerName.ToLowerInvariant(),
    };

    // A SQLite "database name" is a file path, so it is never a tag; a server database's name is.
    internal static string? NamespaceOf(string providerName, DbCommand command)
    {
        if (string.Equals(providerName, "SQLite", StringComparison.Ordinal))
            return null;
        var database = command.Connection?.Database;
        return string.IsNullOrEmpty(database) ? null : database;
    }

    internal static string StatementOperation(SpoTraceOperation operation) => operation switch
    {
        SpoTraceOperation.Get or SpoTraceOperation.Query or SpoTraceOperation.Load => "SELECT",
        SpoTraceOperation.Insert => "INSERT",
        SpoTraceOperation.Update => "UPDATE",
        SpoTraceOperation.Delete => "DELETE",
        SpoTraceOperation.Schema => "SCHEMA",
        _ => "RAW",
    };

    /// <summary>Starts an operation span; null when no listener samples the source.</summary>
    internal static Activity? StartOperation(string span, string providerName, string? dataLayer)
    {
        if (!Source.HasListeners())
            return null;
        var activity = Source.StartActivity(span, ActivityKind.Internal);
        if (activity is not { IsAllDataRequested: true })
            return activity;
        activity.SetTag(DbSystemName, SystemOf(providerName));
        activity.SetTag(DbOperationName, span[4..]);
        if (dataLayer is not null)
            activity.SetTag(SpoDataLayer, dataLayer);
        return activity;
    }

    /// <summary>Starts a statement span, a child of the current operation span; null when no listener samples it.</summary>
    internal static Activity? StartStatement(SpoTraceOperation operation, string? entity, string sql, string providerName, DbCommand command)
    {
        var activity = Source.StartActivity(Statement, ActivityKind.Client);
        if (activity is not { IsAllDataRequested: true })
            return activity;
        activity.SetTag(DbSystemName, SystemOf(providerName));
        if (NamespaceOf(providerName, command) is { } database)
            activity.SetTag(DbNamespace, database);
        activity.SetTag(DbOperationName, StatementOperation(operation));
        if (entity is not null)
            activity.SetTag(SpoEntity, entity);
        activity.SetTag(DbQueryText, sql);
        return activity;
    }

    /// <summary>
    /// The parameter values of a statement span (card P1.F23.4), one tag <c>db.query.parameter.&lt;name&gt;</c> each, the name without its marker
    /// character, or the position when the parameter has no name. <paramref name="shown"/> is already redacted.
    /// </summary>
    internal static void AddParameters(Activity? span, DbCommand command, string[] shown)
    {
        if (span is not { IsAllDataRequested: true })
            return;
        for (var i = 0; i < shown.Length; i++)
        {
            var name = command.Parameters[i].ParameterName.TrimStart('@', ':', '$');
            span.SetTag(DbQueryParameter + (name.Length == 0 ? i.ToString(System.Globalization.CultureInfo.InvariantCulture) : ValueRedaction.Printable(name)), shown[i]);
        }
    }

    /// <summary>The current activity when it is one of this source's operation spans.</summary>
    internal static Activity? CurrentOperation()
    {
        var current = Activity.Current;
        return current is not null && ReferenceEquals(current.Source, Source) && !string.Equals(current.OperationName, Statement, StringComparison.Ordinal) ? current : null;
    }

    internal static void AddRows(Activity? span, int rows)
    {
        if (span is not { IsAllDataRequested: true })
            return;
        span.SetTag(SpoRows, (span.GetTagItem(SpoRows) is int before ? before : 0) + rows);
    }

    /// <summary>Adds the retry event to the current span: the attempt number and the error code, never a message (card P1.F23.6).</summary>
    internal static void NoteRetry(Activity? span, int attempt, string? code)
    {
        if (span is not { IsAllDataRequested: true })
            return;
        var tags = new ActivityTagsCollection { ["spo.retry.attempt"] = attempt };
        if (code is not null)
            tags[SpoErrorCodeTag] = code;
        span.AddEvent(new ActivityEvent(RetryEvent, tags: tags));
    }

    /// <summary>Marks a span failed: the error status, <c>error.type</c> and an exception event with the type and the code only.</summary>
    internal static void Fail(Activity? span, Exception exception, bool recordEvent = true)
    {
        if (span is not { IsAllDataRequested: true })
            return;
        var code = SpoErrorCode.Of(exception);
        var type = exception.GetType().FullName ?? exception.GetType().Name;
        span.SetStatus(ActivityStatusCode.Error);
        span.SetTag(ErrorType, code ?? type);
        if (!recordEvent)
            return;
        var tags = new ActivityTagsCollection { [ExceptionType] = type };
        if (code is not null)
            tags[SpoErrorCodeTag] = code;
        span.AddEvent(new ActivityEvent(ExceptionEvent, tags: tags));
    }
}
