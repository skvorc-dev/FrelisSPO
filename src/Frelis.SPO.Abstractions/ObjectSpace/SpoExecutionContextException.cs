using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Thrown when an ObjectSpace is created with an execution context that does not fit the model; no ObjectSpace is created (P1.F10.1).</summary>
/// <remarks>The message names the member of <see cref="ISpoExecutionContext"/>, never a value. Experimental (D-64).</remarks>
public sealed class SpoExecutionContextException : Exception
{
    /// <summary>Tenant mode is on and the context has no tenant.</summary>
    public const string TenantMissingCode = "SPO1144";

    /// <summary>Company mode is on and the context has no current company.</summary>
    public const string CurrentCompanyMissingCode = "SPO1145";

    /// <summary>The context's current company is not one of its active companies.</summary>
    public const string CurrentCompanyNotActiveCode = "SPO1146";

    /// <summary>A context claims to be a system context outside a system ObjectSpace.</summary>
    public const string SystemNotAllowedCode = "SPO1147";

    /// <summary>The model has security and the context was not sealed by its security service (card P1.F14.2, D-177).</summary>
    public const string NotSealedCode = "SPO1295";

    internal SpoExecutionContextException(SpoExecutionContextKind kind)
        : base(AbstractionsMessages.ExecutionContext(kind))
    {
        Kind = kind;
        (Code, Member) = kind switch
        {
            SpoExecutionContextKind.TenantMissing => (TenantMissingCode, nameof(ISpoExecutionContext.TenantId)),
            SpoExecutionContextKind.CurrentCompanyMissing => (CurrentCompanyMissingCode, nameof(ISpoExecutionContext.CurrentCompanyId)),
            SpoExecutionContextKind.CurrentCompanyNotActive => (CurrentCompanyNotActiveCode, nameof(ISpoExecutionContext.ActiveCompanyIds)),
            SpoExecutionContextKind.NotSealed => (NotSealedCode, nameof(ISpoExecutionContext)),
            _ => (SystemNotAllowedCode, nameof(ISpoExecutionContext.IsSystem)),
        };
    }

    /// <summary>The stable error code, one of the constants on this type.</summary>
    public string Code { get; }

    /// <summary>Why the context was refused.</summary>
    public SpoExecutionContextKind Kind { get; }

    /// <summary>The name of the <see cref="ISpoExecutionContext"/> member that is missing or wrong.</summary>
    public string Member { get; }

    /// <summary>Checks a context for an ObjectSpace being created; returns it unchanged when it fits.</summary>
    internal static ISpoExecutionContext Check(ISpoExecutionContext context, bool tenantMode, bool companyMode, bool systemSpace)
    {
        // Only a context this assembly built for the factory's system ObjectSpace may claim IsSystem, and only there: enforcement never
        // trusts the flag from an application's own implementation.
        if (context.IsSystem && !(systemSpace && context is SpoExecutionContext))
            throw new SpoExecutionContextException(SpoExecutionContextKind.SystemNotAllowed);
        // The all-tenants system ObjectSpace has no tenant; it is read-only and its scope selects every tenant (card P1.F10.10).
        if (tenantMode && context.TenantId is null && !(systemSpace && context is SpoExecutionContext { AllTenants: true }))
            throw new SpoExecutionContextException(SpoExecutionContextKind.TenantMissing);
        // A system ObjectSpace has no current company: it sees all or the chosen companies of its tenant (card P1.F10.10).
        if (companyMode && !systemSpace)
        {
            if (context.CurrentCompanyId is not { } current)
                throw new SpoExecutionContextException(SpoExecutionContextKind.CurrentCompanyMissing);
            if (context.ActiveCompanyIds is not { } active || !active.Contains(current))
                throw new SpoExecutionContextException(SpoExecutionContextKind.CurrentCompanyNotActive);
        }
        return context;
    }
}
