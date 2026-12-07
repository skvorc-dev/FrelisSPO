using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>
/// Thrown when the protected fields of a tenant are used and its root key is not available (D-93, SPO1330): the key provider failed
/// or returned no key, or none of the right length.
/// </summary>
/// <remarks>
/// Reads and writes of the tenant's protected fields throw; its other fields and every other tenant keep working. A value is never
/// returned empty instead. The provider's own exception, when it threw, is the <see cref="Exception.InnerException"/>. The message names
/// the tenant, never a key. Experimental (D-64).
/// </remarks>
public sealed class SpoTenantKeyUnavailableException : Exception
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1330";

    internal SpoTenantKeyUnavailableException(Guid tenantId, Exception? innerException = null)
        : base(AbstractionsMessages.TenantKeyUnavailable(tenantId), innerException) => TenantId = tenantId;

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The tenant whose root key is not available; <see cref="Guid.Empty"/> without tenant mode.</summary>
    public Guid TenantId { get; }
}
