namespace Frelis.SPO.Abstractions.Audit;

/// <summary>Summary returned by <see cref="ISpoAudit.Seal"/> / <see cref="ISpoAudit.SealAsync"/> (D-92, card P1.F15.13).</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SpoAuditSealResult
{
    internal SpoAuditSealResult(long entriesSealed, long? sealNumber, long? fromSequence, long? toSequence)
    {
        EntriesSealed = entriesSealed;
        SealNumber = sealNumber;
        FromSequence = fromSequence;
        ToSequence = toSequence;
    }

    /// <summary>Number of audit entries sealed by this call.</summary>
    public long EntriesSealed { get; }

    /// <summary>The new seal's sequence number, or null when no entries qualified.</summary>
    public long? SealNumber { get; }

    /// <summary>First entry sequence number covered by the seal, or null when no entries qualified.</summary>
    public long? FromSequence { get; }

    /// <summary>Last entry sequence number covered by the seal, or null when no entries qualified.</summary>
    public long? ToSequence { get; }
}
