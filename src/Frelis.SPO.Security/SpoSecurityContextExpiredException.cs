using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>Thrown at the first database call of an ObjectSpace whose sealed context is no longer valid: its user was deactivated or its security stamp changed (card P1.F14.5, D-89).</summary>
/// <remarks>
/// <para>Experimental (D-64). The context was good when the security service issued it; the data of the tenant has changed since, and the ObjectSpace refused to
/// work on. The message and the code are the same for every reason, so a caller learns nothing about the user. The ObjectSpace stays unopened: nothing was sent
/// to the database on its behalf. The application signs the user in again and issues a new context. It is also thrown from inside a commit that finds the context
/// expired after the ObjectSpace's first call; the commit is rolled back and nothing is written.</para>
/// <para>Only built-in users can expire this way. An external identity has no stamp, active flag or lockout in FrankenSPO: ending its access is the
/// application's own sign-in's job, and its context lives as long as the application keeps it.</para>
/// </remarks>
public sealed class SpoSecurityContextExpiredException : Exception, Frelis.SPO.Core.Model.ISpoWireSecurityFailure
{
    /// <summary>The stable error code of the exception.</summary>
    public const string ErrorCode = "SPO1311";

    internal SpoSecurityContextExpiredException()
        : base(SecurityMessages.ContextExpired)
    {
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;
}
