namespace Frelis.SPO.Abstractions.Audit;

/// <summary>One field change recorded in <c>spo_audit_value</c> (D-92, card P1.F15.10).</summary>
/// <remarks>
/// Experimental (D-64). Protected and masked values are returned in their shown form (<c>[gdpr]</c>, <c>[privacy]</c>,
/// mask hint <c>****1234</c>, <c>[excluded]</c>, or <c>[42 KB]</c>) until decrypted via <see cref="ISpoAudit.Decrypt"/>.
/// A value whose row moved to another person in the entry's save has two keys: the old value belongs to the former person, the new one to the new
/// person. After an erasure only that side reads <c>[erased]</c>; <see cref="IsErased"/> and <see cref="IsDecrypted"/> may then both be true.
/// Fields denied by <c>ISpoFieldAccess</c> are returned as <c>[denied]</c> and cannot be decrypted.
/// </remarks>
public sealed class SpoAuditValue
{
    internal SpoAuditValue(
        int fieldNumber,
        string fieldName,
        SpoAuditTreatment treatment,
        string? oldValue,
        string? newValue,
        string? oldHint,
        string? newHint,
        Guid? keyId,
        bool isDecrypted,
        bool isErased,
        bool isFieldDenied,
        string? storedOldValue,
        string? storedNewValue)
    {
        FieldNumber = fieldNumber;
        FieldName = fieldName;
        Treatment = treatment;
        OldValue = oldValue;
        NewValue = newValue;
        OldHint = oldHint;
        NewHint = newHint;
        KeyId = keyId;
        IsDecrypted = isDecrypted;
        IsErased = isErased;
        IsFieldDenied = isFieldDenied;
        StoredOldValue = storedOldValue;
        StoredNewValue = storedNewValue;
    }

    /// <summary>The stable field number of the property (<c>[SpoField]</c>).</summary>
    public int FieldNumber { get; }

    /// <summary>The CLR name of the property at the time the entry was written.</summary>
    public string FieldName { get; }

    /// <summary>The audit treatment applied when storing this field value.</summary>
    public SpoAuditTreatment Treatment { get; }

    /// <summary>The old value in shown form, or plaintext when <see cref="IsDecrypted"/> is true.</summary>
    public string? OldValue { get; }

    /// <summary>The new value in shown form, or plaintext when <see cref="IsDecrypted"/> is true.</summary>
    public string? NewValue { get; }

    /// <summary>The optional mask hint for the old value (e.g. <c>****1234</c>).</summary>
    public string? OldHint { get; }

    /// <summary>The optional mask hint for the new value (e.g. <c>****1234</c>).</summary>
    public string? NewHint { get; }

    /// <summary>The encryption/HMAC key identifier used for this value, or null for plain/excluded/size-only fields; the new value's when the two sides have their own.</summary>
    public Guid? KeyId { get; }

    /// <summary>True when protected/masked ciphertext was decrypted into <see cref="OldValue"/> or <see cref="NewValue"/>.</summary>
    public bool IsDecrypted { get; }

    /// <summary>True when decryption found that the encryption key of the old or the new value was destroyed; that side reads <c>[erased]</c>.</summary>
    public bool IsErased { get; }

    internal bool IsFieldDenied { get; }
    internal string? StoredOldValue { get; }
    internal string? StoredNewValue { get; }
}
