namespace Frelis.SPO.Abstractions.Audit;

/// <summary>Reconstructed state of one property in a <see cref="SpoAuditSnapshot{T}"/> (D-92, card P1.F15.11).</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SpoAuditFieldState
{
    internal SpoAuditFieldState(int fieldNumber, string fieldName, SpoAuditFieldStatus status, object? value, string? reason = null)
    {
        FieldNumber = fieldNumber;
        FieldName = fieldName;
        Status = status;
        Value = value;
        Reason = reason;
    }

    /// <summary>Stable field number of the property.</summary>
    public int FieldNumber { get; }

    /// <summary>Current CLR name of the property on the entity.</summary>
    public string FieldName { get; }

    /// <summary>Whether the value is <see cref="SpoAuditFieldStatus.Known"/>, <see cref="SpoAuditFieldStatus.Unknown"/>, or <see cref="SpoAuditFieldStatus.Erased"/>.</summary>
    public SpoAuditFieldStatus Status { get; }

    /// <summary>The reconstructed CLR value when <see cref="Status"/> is <see cref="SpoAuditFieldStatus.Known"/>; otherwise null.</summary>
    public object? Value { get; }

    /// <summary>Short reason when <see cref="Status"/> is not <see cref="SpoAuditFieldStatus.Known"/> (e.g. <c>excluded</c>, <c>hashed</c>, <c>erased</c>).</summary>
    public string? Reason { get; }
}
