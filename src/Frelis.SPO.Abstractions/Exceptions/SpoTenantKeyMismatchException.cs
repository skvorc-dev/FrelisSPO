using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>
/// Thrown when the root key given for a tenant does not open the keys stored for it (D-93, SPO1331): the key is another tenant's or an
/// old one, the server key of the database option is wrong, or a stored key was changed.
/// </summary>
/// <remarks>
/// Raised at the tenant's first use, before anything is read or written under the key. The stored keys act as check values: a wrapped
/// key that does not authenticate under the root is the proof. The message names the tenant, never a key. Experimental (D-64).
/// </remarks>
public sealed class SpoTenantKeyMismatchException : Exception
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1331";

    internal SpoTenantKeyMismatchException(Guid tenantId)
        : base(AbstractionsMessages.TenantKeyMismatch(tenantId)) => TenantId = tenantId;

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The tenant whose root key does not fit; <see cref="Guid.Empty"/> without tenant mode.</summary>
    public Guid TenantId { get; }
}
