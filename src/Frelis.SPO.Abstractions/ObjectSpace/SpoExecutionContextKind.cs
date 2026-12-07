namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Why an ObjectSpace refused its execution context (P1.F10.1).</summary>
public enum SpoExecutionContextKind
{
    /// <summary>Tenant mode is on and <see cref="ISpoExecutionContext.TenantId"/> is not set (SPO1144).</summary>
    TenantMissing,
    /// <summary>Company mode is on and <see cref="ISpoExecutionContext.CurrentCompanyId"/> is not set (SPO1145).</summary>
    CurrentCompanyMissing,
    /// <summary>The current company is not one of <see cref="ISpoExecutionContext.ActiveCompanyIds"/> (SPO1146).</summary>
    CurrentCompanyNotActive,
    /// <summary>A context claims <see cref="ISpoExecutionContext.IsSystem"/> outside a system ObjectSpace (SPO1147).</summary>
    SystemNotAllowed,
    /// <summary>The model has security (<c>UseSecurity</c>) and the context was not sealed by its security service (SPO1295).</summary>
    NotSealed,
}
