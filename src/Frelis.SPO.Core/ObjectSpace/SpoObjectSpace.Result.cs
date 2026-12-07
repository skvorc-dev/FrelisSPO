using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Core.ObjectSpace;

internal sealed partial class SpoObjectSpace
{
    private int resultsBuilt;

    /// <summary>How many non-empty results this ObjectSpace has built; a test reads it.</summary>
    internal int ResultsBuilt => resultsBuilt;

    // D-80: the result of one commit, built once. Lists are created only when they have content; nothing written means the shared Empty.
    private SpoCommitResult BuildResult(
        List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> written, List<LinkChangeSet.Change>? links, bool pending)
    {
        if (written.Count == 0 && links is not { Count: > 0 })
            return SpoCommitResult.Empty;
        resultsBuilt++;
        List<SPOLiteObject>? inserted = null, updated = null, deleted = null, restored = null, purged = null;
        for (var i = 0; i < written.Count; i++)
        {
            var (tracked, _, operation) = written[i];
            var list = operation switch
            {
                SpoChangeOperation.Added => inserted ??= [],
                SpoChangeOperation.Updated => updated ??= [],
                SpoChangeOperation.Deleted => deleted ??= [],
                SpoChangeOperation.Restored => restored ??= [],
                _ => purged ??= [],
            };
            list.Add(tracked.Entity);
        }
        return new SpoCommitResult(inserted, updated, deleted, restored, purged, LinkChangesOf(links), pending);
    }

    private static List<SpoLinkChange>? LinkChangesOf(List<LinkChangeSet.Change>? links)
    {
        if (links is not { Count: > 0 })
            return null;
        var changes = new List<SpoLinkChange>(links.Count);
        for (var i = 0; i < links.Count; i++)
        {
            var link = links[i];
            changes.Add(new SpoLinkChange(link.Link.AssociationName, new SpoKeyValue(link.First.SpoKeyObject!), new SpoKeyValue(link.Second.SpoKeyObject!), link.Added));
        }
        return changes;
    }

    // For an unknown outcome of a block: what the block tried to commit, as WrittenSummary lists it.
    private SpoCommitResult BuildWrittenResult(WrittenLayer layer)
    {
        var written = new List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)>(layer.Order.Count);
        for (var i = 0; i < layer.Order.Count; i++)
        {
            var record = layer.Order[i];
            var tracked = record.Tracked;
            var hardDelete = record.Deleted is SpoChangeOperation.Purged || (record.Deleted is not null && !tracked.Info.HasSoftDelete);
            if (record.Inserted && hardDelete)
                continue;
            written.Add((tracked, null, record.Inserted ? SpoChangeOperation.Added
                : record.Deleted ?? (record.Restored ? SpoChangeOperation.Restored : SpoChangeOperation.Updated)));
        }
        return BuildResult(written, layer.Links, false);
    }
}
