namespace Frelis.SPO.Abstractions.Audit;

/// <summary>Result of verifying the audit log's entry hashes and seal chain (D-92, card P1.F15.13).</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SpoAuditVerifyReport
{
    internal SpoAuditVerifyReport(
        bool isValid,
        long sealsChecked,
        long entriesChecked,
        long? firstBrokenSealNumber,
        IReadOnlyList<SpoAuditVerifyFinding> findings)
    {
        IsValid = isValid;
        SealsChecked = sealsChecked;
        EntriesChecked = entriesChecked;
        FirstBrokenSealNumber = firstBrokenSealNumber;
        Findings = findings;
    }

    /// <summary>True when zero findings were reported.</summary>
    public bool IsValid { get; }

    /// <summary>Number of seal rows checked.</summary>
    public long SealsChecked { get; }

    /// <summary>Number of audit entries checked.</summary>
    public long EntriesChecked { get; }

    /// <summary>The lowest seal number that failed verification, or null when all seals verified.</summary>
    public long? FirstBrokenSealNumber { get; }

    /// <summary>All findings reported by verification (empty when <see cref="IsValid"/> is true).</summary>
    public IReadOnlyList<SpoAuditVerifyFinding> Findings { get; }
}
