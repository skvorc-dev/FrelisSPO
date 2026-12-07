using System.Diagnostics;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;

namespace Frelis.SPO.Core.ObjectSpace;

// Operation spans (card P1.F23.2): one span for each outermost call that touches the database, from Enter to Leave, while a listener samples the span source.
// A nested ObjectSpace and a non-persistent one write nothing, and a call a hook makes belongs to the call that runs the hook, so none of them has a span.
internal sealed partial class SpoObjectSpace
{
    private void StartOperationSpan(string call)
    {
        if (parent is not null || inMemorySpace || remote is not null || SpoActivities.SpanOf(call) is not { } name)
            return;
        operationSpan = SpoActivities.StartOperation(name, model.Provider.Name, model.DataLayerName);
    }

    private void EndOperationSpan()
    {
        if (operationSpan is not { } span)
            return;
        operationSpan = null;
        span.Dispose();
    }

    // The entity and the table of the operation; the first statement of the call decides.
    private void TagOperationSpan(EntityInfo info)
    {
        if (operationSpan is { IsAllDataRequested: true } span && span.GetTagItem(SpoActivities.SpoEntity) is null)
        {
            span.SetTag(SpoActivities.SpoEntity, info.Metadata.ClrName);
            span.SetTag(SpoActivities.DbCollectionName, info.Table.Name);
        }
    }

    // The counts per operation of a commit that was written, for the span and the metrics; never a key or a value. Nothing is counted while neither listens.
    private void FinishCommitTelemetry(List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> pending, long started)
    {
        var span = operationSpan is { IsAllDataRequested: true } open ? open : null;
        var measured = SpoMetrics.CommitDuration.Enabled || SpoMetrics.CommitObjects.Enabled;
        if (span is null && !measured)
            return;
        int inserted = 0, updated = 0, deleted = 0;
        for (var i = 0; i < pending.Count; i++)
        {
            switch (pending[i].Operation)
            {
                case SpoChangeOperation.Added: inserted++; break;
                case SpoChangeOperation.Updated: updated++; break;
                case SpoChangeOperation.Deleted: deleted++; break;
            }
        }
        if (span is not null)
        {
            span.SetTag(SpoActivities.SpoObjectsInserted, inserted);
            span.SetTag(SpoActivities.SpoObjectsUpdated, updated);
            span.SetTag(SpoActivities.SpoObjectsDeleted, deleted);
        }
        if (measured)
            SpoMetrics.RecordCommit(model.Provider.Name, model.DataLayerName, inserted, updated, deleted, Stopwatch.GetElapsedTime(started));
    }

    private void FailOperationSpan(Exception failure) => SpoActivities.Fail(operationSpan, failure);
}
