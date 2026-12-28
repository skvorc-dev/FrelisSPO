using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Audit;

namespace Frelis.SPO.Security;

/// <summary>
/// Maps <see cref="SpoAuditPermission"/> to the security package's named operations (<c>spo.audit.read</c>,
/// <c>spo.audit.decrypt</c>, <c>spo.impersonate</c>) in both built-in and external modes (D-89, D-92, card P1.F14.13).
/// </summary>
/// <remarks>
/// A system execution context is always allowed. Any non-system context that was not sealed by <see cref="ISpoSecurity"/>,
/// or any unknown <see cref="SpoAuditPermission"/> value, fails closed and returns <see langword="false"/>. Experimental (D-64).
/// </remarks>
internal sealed class SecurityAuditAccess : ISpoAuditAccess, ISpoSynchronousAuditAccess
{
    private readonly ISpoSecurity security;

    /// <summary>Creates the audit access adapter backed by <paramref name="security"/>.</summary>
    /// <param name="security">The security service that evaluates named operations.</param>
    internal SecurityAuditAccess(ISpoSecurity security)
    {
        ArgumentNullException.ThrowIfNull(security);
        this.security = security;
    }

    /// <inheritdoc />
    public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsSystem)
            return Task.FromResult(true);
        if (context is not SpoSecurityContext sealedContext)
            return Task.FromResult(false);
        var operation = OperationOf(permission);
        if (operation is null)
            return Task.FromResult(false);
        return security.HasPermissionAsync(sealedContext, operation, cancellationToken);
    }

    bool ISpoSynchronousAuditAccess.IsAllowed(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken)
    {
        if (security is not SecurityService service)
            return IsAllowedAsync(context, permission, cancellationToken).GetAwaiter().GetResult();
        ArgumentNullException.ThrowIfNull(context);
        return context.IsSystem || (context is SpoSecurityContext sealedContext && OperationOf(permission) is { } operation
            && service.HasPermission(sealedContext, operation, cancellationToken));
    }

    private static string? OperationOf(SpoAuditPermission permission) => permission switch
    {
        SpoAuditPermission.Read => SpoSecurityOperations.AuditRead,
        SpoAuditPermission.Decrypt => SpoSecurityOperations.AuditDecrypt,
        SpoAuditPermission.Impersonate => SpoSecurityOperations.Impersonate,
        _ => null,
    };
}
