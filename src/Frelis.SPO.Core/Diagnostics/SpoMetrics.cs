using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;

namespace Frelis.SPO.Core.Diagnostics;

/// <summary>
/// The instruments of FrankenSPO (card P1.F23.3, D-120): one <see cref="Meter"/> named <see cref="MeterName"/>. Add it to a metrics pipeline with
/// <c>AddMeter(SpoMetrics.MeterName)</c>.
/// </summary>
/// <remarks>
/// Histograms (seconds): <c>spo.commit.duration</c>, <c>spo.query.duration</c>, <c>spo.command.duration</c>. Counters: <c>spo.commit.objects</c> (by
/// <c>spo.operation</c>), <c>spo.retry.attempts</c>, <c>spo.lock.timeouts</c>, <c>spo.concurrency.conflicts</c>, and the statement cache's
/// <c>spo.cache.hits</c>, <c>spo.cache.misses</c>, <c>spo.cache.uncacheable</c>, <c>spo.cache.evictions</c>, and the batches' <c>spo.batch.executed</c>,
/// <c>spo.batch.reruns</c>, <c>spo.batch.reruns.passed</c>, <c>spo.batch.fallbacks</c> with the histogram <c>spo.batch.rows</c>. Up-down counter: <c>spo.objectspace.open</c>.
/// Tags are drawn from <c>db.system.name</c>, <c>spo.datalayer</c> (a named layer), <c>spo.entity</c> (a model class, so a bounded set) and
/// <c>spo.operation</c>; no tag is ever a key, a value or SQL text. A failed commit or statement is not measured by the duration histograms. Nothing is
/// measured, timed or allocated while no listener is subscribed to an instrument. Experimental (D-64).
/// </remarks>
public static class SpoMetrics
{
    /// <summary>The name of the <see cref="Meter"/>.</summary>
    public const string MeterName = "Frelis.SPO";

    internal const string TagSystem = "db.system.name";
    internal const string TagDataLayer = "spo.datalayer";
    internal const string TagEntity = "spo.entity";
    internal const string TagOperation = "spo.operation";

    private static readonly Meter Meter = new(MeterName, typeof(SpoMetrics).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    internal static readonly Histogram<double> CommitDuration = Meter.CreateHistogram<double>("spo.commit.duration", "s", "The time a commit took, from its first check to the end of its transaction.");
    internal static readonly Histogram<double> QueryDuration = Meter.CreateHistogram<double>("spo.query.duration", "s", "The time a reading statement took to its last row.");
    internal static readonly Histogram<double> CommandDuration = Meter.CreateHistogram<double>("spo.command.duration", "s", "The time any statement took.");
    internal static readonly Counter<long> CommitObjects = Meter.CreateCounter<long>("spo.commit.objects", "{object}", "The objects a commit wrote, by operation.");
    internal static readonly Counter<long> RetryAttempts = Meter.CreateCounter<long>("spo.retry.attempts", "{attempt}", "The retries after a transient error.");
    internal static readonly Counter<long> LockTimeouts = Meter.CreateCounter<long>("spo.lock.timeouts", "{timeout}", "The calls that gave up waiting for a lock.");
    internal static readonly Counter<long> ConcurrencyConflicts = Meter.CreateCounter<long>("spo.concurrency.conflicts", "{conflict}", "The commits refused because a row was changed meanwhile.");
    internal static readonly UpDownCounter<long> ObjectSpacesOpen = Meter.CreateUpDownCounter<long>("spo.objectspace.open", "{objectspace}", "The ObjectSpaces that are open.");
    internal static readonly Counter<long> CacheHits = Meter.CreateCounter<long>("spo.cache.hits", "{lookup}", "The statement cache lookups that found a plan or template.");
    internal static readonly Counter<long> CacheMisses = Meter.CreateCounter<long>("spo.cache.misses", "{lookup}", "The statement cache lookups that found nothing.");
    internal static readonly Counter<long> CacheUncacheable = Meter.CreateCounter<long>("spo.cache.uncacheable", "{statement}", "The statements that cannot be cached (a projection, a join, a searchable field and so on).");
    internal static readonly Counter<long> CacheEvictions = Meter.CreateCounter<long>("spo.cache.evictions", "{entry}", "The statement cache entries pushed out by newer ones.");

    internal static readonly Counter<long> Batches = Meter.CreateCounter<long>("spo.batch.executed", "{batch}", "The statements or batches of several rows a commit sent.");
    internal static readonly Histogram<long> BatchRows = Meter.CreateHistogram<long>("spo.batch.rows", "{row}", "The rows of each statement or batch of several rows.");
    internal static readonly Counter<long> BatchReruns = Meter.CreateCounter<long>("spo.batch.reruns", "{rerun}", "The failed batches whose rows were written again one by one, to name the row that fails.");
    internal static readonly Counter<long> BatchRerunsPassed = Meter.CreateCounter<long>("spo.batch.reruns.passed", "{rerun}", "The re-runs in which every row passed, so the commit was refused (SPO1112).");
    internal static readonly Counter<long> BatchFallbacks = Meter.CreateCounter<long>("spo.batch.fallbacks", "{row}", "The rows written one at a time, with batching on, because their class or write cannot be batched.");

    /// <summary>The instruments, name and unit, in the order of the golden list.</summary>
    internal static readonly IReadOnlyList<(string Name, string Unit)> Instruments =
    [
        ("spo.commit.duration", "s"), ("spo.query.duration", "s"), ("spo.command.duration", "s"), ("spo.commit.objects", "{object}"), ("spo.retry.attempts", "{attempt}"),
        ("spo.lock.timeouts", "{timeout}"), ("spo.concurrency.conflicts", "{conflict}"), ("spo.objectspace.open", "{objectspace}"), ("spo.cache.hits", "{lookup}"),
        ("spo.cache.misses", "{lookup}"), ("spo.cache.uncacheable", "{statement}"), ("spo.cache.evictions", "{entry}"), ("spo.batch.executed", "{batch}"),
        ("spo.batch.rows", "{row}"), ("spo.batch.reruns", "{rerun}"), ("spo.batch.reruns.passed", "{rerun}"), ("spo.batch.fallbacks", "{row}"),
    ];

    /// <summary>Whether a listener is subscribed to a duration histogram, so statements must be timed for it.</summary>
    internal static bool TimesStatements => CommandDuration.Enabled || QueryDuration.Enabled;

    /// <summary>The tags of a measurement; only the parts that are known.</summary>
    internal static TagList Tags(string provider, string? dataLayer, string? entity = null, string? operation = null)
    {
        var tags = new TagList { { TagSystem, SpoActivities.SystemOf(provider) } };
        if (dataLayer is not null)
            tags.Add(TagDataLayer, dataLayer);
        if (entity is not null)
            tags.Add(TagEntity, entity);
        if (operation is not null)
            tags.Add(TagOperation, operation);
        return tags;
    }

    internal static void RecordStatement(string provider, string? dataLayer, SpoTraceOperation operation, string? entity, TimeSpan elapsed)
    {
        var enabledCommand = CommandDuration.Enabled;
        var enabledQuery = QueryDuration.Enabled && operation is SpoTraceOperation.Get or SpoTraceOperation.Query or SpoTraceOperation.Load;
        if (!enabledCommand && !enabledQuery)
            return;
        var tags = Tags(provider, dataLayer, entity, OperationName(operation));
        if (enabledCommand)
            CommandDuration.Record(elapsed.TotalSeconds, tags);
        if (enabledQuery)
            QueryDuration.Record(elapsed.TotalSeconds, tags);
    }

    internal static string OperationName(SpoTraceOperation operation) => operation switch
    {
        SpoTraceOperation.Get => "get",
        SpoTraceOperation.Query => "query",
        SpoTraceOperation.Load => "load",
        SpoTraceOperation.Insert => "insert",
        SpoTraceOperation.Update => "update",
        SpoTraceOperation.Delete => "delete",
        SpoTraceOperation.Schema => "schema",
        _ => "raw",
    };

    internal static void RecordCommit(string provider, string? dataLayer, int inserted, int updated, int deleted, TimeSpan elapsed)
    {
        if (CommitDuration.Enabled)
            CommitDuration.Record(elapsed.TotalSeconds, Tags(provider, dataLayer));
        if (!CommitObjects.Enabled)
            return;
        if (inserted > 0)
            CommitObjects.Add(inserted, Tags(provider, dataLayer, operation: "insert"));
        if (updated > 0)
            CommitObjects.Add(updated, Tags(provider, dataLayer, operation: "update"));
        if (deleted > 0)
            CommitObjects.Add(deleted, Tags(provider, dataLayer, operation: "delete"));
    }

    internal static bool ObjectSpaceOpened(string provider, string? dataLayer)
    {
        if (ObjectSpacesOpen.Enabled)
            ObjectSpacesOpen.Add(1, Tags(provider, dataLayer));
        return true;
    }

    internal static void ObjectSpaceClosed(string provider, string? dataLayer)
    {
        if (ObjectSpacesOpen.Enabled)
            ObjectSpacesOpen.Add(-1, Tags(provider, dataLayer));
    }

    // Card P1.F6.11. Every one of these is a check of one flag while nobody listens; the operation is a name of OperationName's.
    internal static void NoteBatch(string provider, string? dataLayer, string entity, SpoTraceOperation operation, int rows)
    {
        if (!Batches.Enabled && !BatchRows.Enabled)
            return;
        var tags = Tags(provider, dataLayer, entity, OperationName(operation));
        if (Batches.Enabled)
            Batches.Add(1, tags);
        if (BatchRows.Enabled)
            BatchRows.Record(rows, tags);
    }

    internal static void NoteBatchRerun(string provider, string? dataLayer, string entity, SpoTraceOperation operation, bool passed)
    {
        var counter = passed ? BatchRerunsPassed : BatchReruns;
        if (counter.Enabled)
            counter.Add(1, Tags(provider, dataLayer, entity, OperationName(operation)));
    }

    internal static void NoteBatchFallback(string provider, string? dataLayer, string entity, SpoTraceOperation operation)
    {
        if (BatchFallbacks.Enabled)
            BatchFallbacks.Add(1, Tags(provider, dataLayer, entity, OperationName(operation)));
    }

    /// <summary>Counts one retry after a transient error (card P1.F23.6, F23.8); tagged with the provider and the layer only.</summary>
    internal static void NoteRetry(string provider, string? dataLayer)
    {
        if (RetryAttempts.Enabled)
            RetryAttempts.Add(1, Tags(provider, dataLayer));
    }

    internal static void NoteLockTimeout(string provider, string? dataLayer)
    {
        if (LockTimeouts.Enabled)
            LockTimeouts.Add(1, Tags(provider, dataLayer));
    }

    internal static void NoteConcurrencyConflict(string provider, string? dataLayer, string entity)
    {
        if (ConcurrencyConflicts.Enabled)
            ConcurrencyConflicts.Add(1, Tags(provider, dataLayer, entity));
    }
}
