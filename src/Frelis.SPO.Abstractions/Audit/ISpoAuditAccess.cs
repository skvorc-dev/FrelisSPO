using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Abstractions.Audit;

/// <summary>
/// Decides whether an execution context holds an audit permission (D-92, D-89, card P1.F14.13).
/// </summary>
/// <remarks>
/// Fail closed: without a registered implementation, only a system ObjectSpace holds audit permissions. The security package
/// provides <c>SpoSecurity.CreateAuditAccess</c>, mapping <see cref="SpoAuditPermission"/> to the named operations
/// <c>spo.audit.read</c>, <c>spo.audit.decrypt</c> and <c>spo.impersonate</c>. Experimental (D-64).
/// </remarks>
public interface ISpoAuditAccess
{
    /// <summary>Whether <paramref name="context"/> is granted <paramref name="permission"/>.</summary>
    /// <param name="context">The execution context to check.</param>
    /// <param name="permission">The audit permission requested.</param>
    /// <param name="cancellationToken">Cancels the check if permission resolution needs to read from storage.</param>
    /// <returns>True when granted; false otherwise.</returns>
    Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default);
}
