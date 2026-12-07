namespace Frelis.SPO.Abstractions.Audit;

/// <summary>Summary returned by <see cref="ISpoAudit.Purge"/> / <see cref="ISpoAudit.PurgeAsync"/> (D-92, card P1.F15.10).</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SpoAuditPurgeResult
{
    internal SpoAuditPurgeResult(long entriesRemoved, long? fromSequence, long? toSequence, long? purgeSealNumber, Guid? purgeEntryId)
    {
        EntriesRemoved = entriesRemoved;
        FromSequence = fromSequence;
        ToSequence = toSequence;
        PurgeSealNumber = purgeSealNumber;
        PurgeEntryId = purgeEntryId;
    }

    /// <summary>Number of <c>spo_audit</c> rows removed.</summary>
    public long EntriesRemoved { get; }

    /// <summary>First sequence number removed, or null when nothing was purged.</summary>
    public long? FromSequence { get; }

    /// <summary>Last sequence number removed, or null when nothing was purged.</summary>
    public long? ToSequence { get; }

    /// <summary>Seal number of the purge seal written to <c>spo_audit_seal</c>, or null when nothing was purged.</summary>
    public long? PurgeSealNumber { get; }

    /// <summary>Entry id of the <see cref="SpoAuditKind.AuditPurge"/> entry written, or null when nothing was purged.</summary>
    public Guid? PurgeEntryId { get; }
}
