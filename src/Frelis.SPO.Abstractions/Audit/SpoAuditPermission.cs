namespace Frelis.SPO.Abstractions.Audit;

/// <summary>The audit permissions checked through <see cref="ISpoAuditAccess"/> (D-92, D-89, card P1.F14.13).</summary>
/// <remarks>Experimental (D-64).</remarks>
public enum SpoAuditPermission
{
    /// <summary>Reading audit entries (<c>spo.audit.read</c>).</summary>
    Read = 1,

    /// <summary>Decrypting protected values inside audit entries (<c>spo.audit.decrypt</c>).</summary>
    Decrypt = 2,

    /// <summary>Acting on behalf of another actor (<c>spo.impersonate</c>).</summary>
    Impersonate = 3,
}
