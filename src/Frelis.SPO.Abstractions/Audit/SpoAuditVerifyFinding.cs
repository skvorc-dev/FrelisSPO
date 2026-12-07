namespace Frelis.SPO.Abstractions.Audit;

/// <summary>One tamper-evidence finding returned in <see cref="SpoAuditVerifyReport.Findings"/> (D-92, card P1.F15.13).</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SpoAuditVerifyFinding
{
    internal SpoAuditVerifyFinding(SpoAuditVerifyFindingKind kind, long? sealNumber, long? sequence, Guid? entryId, string detail)
    {
        Kind = kind;
        SealNumber = sealNumber;
        Sequence = sequence;
        EntryId = entryId;
        Detail = detail;
    }

    /// <summary>The category of finding.</summary>
    public SpoAuditVerifyFindingKind Kind { get; }

    /// <summary>The seal number where the finding occurred, if applicable.</summary>
    public long? SealNumber { get; }

    /// <summary>The entry sequence number where the finding occurred, if applicable.</summary>
    public long? Sequence { get; }

    /// <summary>The entry id where the finding occurred, if applicable.</summary>
    public Guid? EntryId { get; }

    /// <summary>Diagnostic detail (never contains entity field values).</summary>
    public string Detail { get; }
}
