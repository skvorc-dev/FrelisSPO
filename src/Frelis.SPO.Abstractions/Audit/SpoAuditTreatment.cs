namespace Frelis.SPO.Abstractions.Audit;

/// <summary>How a field's old and new values are stored and displayed in the audit trail (D-92, D-93, card P1.F15.1).</summary>
/// <remarks>
/// Experimental (D-64). Effective precedence at model activation:
/// <see cref="Exclude"/> &gt; personal (<see cref="Personal"/> / <see cref="SizeOnly"/>) or confidential (<see cref="Confidential"/> / <see cref="SizeOnly"/>)
/// &gt; <see cref="Mask"/> &gt; <see cref="Hash"/> (big values) &gt; <see cref="Plain"/>.
/// </remarks>
public enum SpoAuditTreatment
{
    /// <summary>Stored as invariant text and shown as the value.</summary>
    Plain = 0,

    /// <summary>Personal data (<c>[SpoGdpr]</c>): stored encrypted under the data subject's key and shown as <c>[gdpr]</c>.</summary>
    Personal = 1,

    /// <summary>Confidential data (<c>[SpoPrivacy]</c>): stored encrypted under the tenant privacy key and shown as <c>[privacy]</c>.</summary>
    Confidential = 2,

    /// <summary>Masked (<c>[SpoAuditMask]</c>): stored encrypted under the audit key alongside a masked hint (e.g. <c>****1234</c>).</summary>
    Mask = 3,

    /// <summary>Big value (<c>byte[]</c>, delayed property, or file): stored as byte size and keyed HMAC-SHA256 under the audit key, shown as size.</summary>
    Hash = 4,

    /// <summary>Big value that is also personal or confidential: stored as byte size only, no hash and no ciphertext.</summary>
    SizeOnly = 5,

    /// <summary>Excluded (<c>[SpoAuditExclude]</c>): the log records that the field changed and stores no value.</summary>
    Exclude = 6,
}
