namespace Frelis.SPO.Security;

/// <summary>The outcome of built-in sign-in. Experimental (D-64).</summary>
public sealed class SpoSignInResult
{
    internal SpoSignInResult(SpoSignInStatus status, SpoSecurityContext? context = null, SpoPendingHandle? pending = null, SpoSignInFailureReason failureReason = default)
    {
        Status = status;
        Context = context;
        Pending = pending;
        FailureReason = failureReason;
    }

    /// <summary>A safe diagnostic reason for a failed continuation, when available.</summary>
    public SpoSignInFailureReason FailureReason { get; }

    /// <summary>The stage of sign-in reached by the request.</summary>
    public SpoSignInStatus Status { get; }

    /// <summary>The sealed context after successful sign-in. Select an allowed company before opening a company-scoped ObjectSpace.</summary>
    public SpoSecurityContext? Context { get; }

    /// <summary>The short-lived credential for the required next step. Keep it private.</summary>
    public SpoPendingHandle? Pending { get; }
}
