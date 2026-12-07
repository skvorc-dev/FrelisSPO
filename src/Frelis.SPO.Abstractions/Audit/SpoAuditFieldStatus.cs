namespace Frelis.SPO.Abstractions.Audit;

/// <summary>Knowledge status of a field in a historical <see cref="SpoAuditSnapshot{T}"/> (D-92, card P1.F15.11).</summary>
/// <remarks>Experimental (D-64).</remarks>
public enum SpoAuditFieldStatus
{
    /// <summary>The field value at the requested point in time is known.</summary>
    Known = 0,

    /// <summary>The field value cannot be reconstructed (excluded, hashed, size-only, protected without Decrypt, denied, or unparseable).</summary>
    Unknown = 1,

    /// <summary>The field value was encrypted with a key that has since been destroyed (erased).</summary>
    Erased = 2,
}
