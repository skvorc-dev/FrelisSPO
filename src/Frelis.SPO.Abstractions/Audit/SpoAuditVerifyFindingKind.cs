namespace Frelis.SPO.Abstractions.Audit;

/// <summary>The kind of tamper-evidence finding reported by <see cref="ISpoAudit.Verify"/> (D-92, card P1.F15.13).</summary>
/// <remarks>Experimental (D-64).</remarks>
public enum SpoAuditVerifyFindingKind
{
    /// <summary>Sealing is disabled (<c>NoSeals()</c>) or no seals exist for the log.</summary>
    NoSeals = 1,

    /// <summary>An entry's recomputed SHA-256 <c>entry_hash</c> does not match its stored hash.</summary>
    EntryHashMismatch = 2,

    /// <summary>An expected sequence number inside a sealed range is missing.</summary>
    EntryMissing = 3,

    /// <summary>Sequence numbers across seals have a gap or unexpected overlap.</summary>
    SequenceGap = 4,

    /// <summary>Seal numbers do not start at 1 or have a gap.</summary>
    SealNumberGap = 5,

    /// <summary>A seal's <c>previous_seal_hash</c> does not equal the preceding seal's <c>seal_hash</c>.</summary>
    SealChainBroken = 6,

    /// <summary>A seal's recomputed HMAC-SHA256 <c>seal_hash</c> does not match its stored hash.</summary>
    SealHashMismatch = 7,

    /// <summary>A seal's recomputed <c>entries_hash</c> over its entries in <c>seq</c> order does not match its stored hash.</summary>
    EntriesHashMismatch = 8,

    /// <summary>A seal references a sealing key id that is unknown or destroyed.</summary>
    UnknownSealingKey = 9,

    /// <summary>An unsealed entry is older than the configured <c>SealLag</c>.</summary>
    UnsealedPastLag = 10,

    /// <summary>A purge seal's recorded last seal hash does not match the purged range's seal.</summary>
    PurgeSealMismatch = 11,
}
