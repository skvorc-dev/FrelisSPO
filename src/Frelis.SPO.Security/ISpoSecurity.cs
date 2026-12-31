using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Security;

/// <summary>The security service of one model: it seals every execution context its ObjectSpaces take (D-149, D-177, card P1.F14.2).</summary>
/// <remarks>
/// <para>Experimental (D-64). Made with <see cref="SpoSecurity.Create"/> from the model's definition. With <c>ExternalIdentity()</c> an
/// application supplies who the user is and calls <see cref="CreateContext(SpoExternalIdentity)"/>; with built-in users it calls <see cref="CreateContextAsync"/>,
/// the server trust boundary for a host that validated a token itself. Each is the wrong call for the other mode and then throws
/// <see cref="SpoSecurityException"/> (SPO1299).</para>
/// <para>Built-in context creation refuses an administrator's lock, an inactive user and a stale stamp; the temporary lockout after failed
/// passwords blocks new password sign-ins only. Password and host-verified external sign-in return a sealed context or a continuation for
/// the required next step.</para>
/// <para>On custom implementations, default sign-in methods return faulted tasks with <see cref="NotSupportedException"/>.</para>
/// </remarks>
public interface ISpoSecurity
{
    /// <summary>Seals the identity an application supplied into an execution context, with no database call (external mode).</summary>
    /// <param name="identity">The user id, role names, tenant and allowed companies from the application's own sign-in.</param>
    /// <returns>The sealed context without a current company. Use the overload that takes a company to set its scope at issuance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="identity"/> is null.</exception>
    /// <exception cref="SpoSecurityException">The identity is not valid (SPO1296): a blank or over-long user id, a blank role name, an empty key, a missing tenant in tenant mode or companies without company mode; or the model has built-in users (SPO1299).</exception>
    SpoSecurityContext CreateContext(SpoExternalIdentity identity);

    /// <summary>Seals an external identity with its initial company selection and local application items.</summary>
    /// <param name="identity">The verified identity supplied by the host.</param>
    /// <param name="companyId">The current company, or null. Company mode requires one before the context can open an ObjectSpace.</param>
    /// <param name="activeCompanyIds">The companies whose rows reads see, or null for the current company only.</param>
    /// <returns>The sealed context for the validated scope.</returns>
    /// <exception cref="SpoSecurityException">The identity is invalid (SPO1296), a company is not allowed (SPO1297), or the model uses built-in users (SPO1299).</exception>
    /// <remarks>A decorator of this interface must forward this overload to the inner service. The default implementation calls
    /// <see cref="CreateContext(SpoExternalIdentity)"/> and then selects the companies, which makes a new context without the
    /// application items of <see cref="SpoSecurityOptions.ContextItems"/>.</remarks>
    SpoSecurityContext CreateContext(SpoExternalIdentity identity, Guid? companyId, IEnumerable<Guid>? activeCompanyIds = null) =>
        CreateContext(identity).WithInitialCompanies(companyId, activeCompanyIds);

    /// <summary>Reads a built-in user and seals a context for it (built-in mode); the server trust boundary of a host that validated a token itself.</summary>
    /// <param name="tenantId">The user's tenant; required in tenant mode.</param>
    /// <param name="userKey">The user's key.</param>
    /// <param name="securityStamp">The stamp the host's token carries; it must still be the user's current stamp.</param>
    /// <param name="companyId">The current company, or null; it must be one the user may use. Required to open an ObjectSpace in company mode.</param>
    /// <param name="activeCompanyIds">The companies whose rows reads see, or null for the current company only; each must be one the user may use.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The sealed context.</returns>
    /// <exception cref="SpoSecurityException">The user is unknown, inactive, locked or the stamp is stale (SPO1298, one generic message for all cases); a company is not allowed (SPO1297); the tenant is missing (SPO1296); or the model has an external identity (SPO1299).</exception>
    /// <remarks>It reads the user in a system ObjectSpace (reason "security context"), so the data layer must allow one (D-166).</remarks>
    Task<SpoSecurityContext> CreateContextAsync(Guid? tenantId, Guid userKey, Guid securityStamp, Guid? companyId = null,
        IEnumerable<Guid>? activeCompanyIds = null, CancellationToken cancellationToken = default);

    /// <summary>Checks the supplied built-in user name and password, and returns the next sign-in stage.</summary>
    /// <param name="tenantId">The tenant ID. It is required in tenant mode.</param>
    /// <param name="userName">The built-in user name to sign in as.</param>
    /// <param name="password">The password supplied for this sign-in.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    Task<SpoSignInResult> SignInWithPasswordAsync(Guid? tenantId, string userName, string password, CancellationToken cancellationToken = default) =>
        Task.FromException<SpoSignInResult>(new NotSupportedException());

    /// <summary>Signs in using a provider and subject already authenticated by the application.</summary>
    /// <remarks>The host must verify the provider's assertion before calling. The provider and subject name an already linked built-in user.</remarks>
    /// <param name="tenantId">The tenant ID. It is required in tenant mode.</param>
    /// <param name="provider">The identifier of the external provider the host authenticated.</param>
    /// <param name="subjectId">The host-verified subject identifier for that provider.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    Task<SpoSignInResult> SignInWithExternalAsync(Guid? tenantId, string provider, string subjectId, CancellationToken cancellationToken = default) =>
        Task.FromException<SpoSignInResult>(new NotSupportedException());

    /// <summary>Replaces the password using a short-lived sign-in continuation for that user and tenant.</summary>
    /// <param name="tenantId">The tenant ID. It is required in tenant mode.</param>
    /// <param name="pending">The sign-in continuation that requires a password change.</param>
    /// <param name="newPassword">The replacement password, subject to the tenant policy.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    Task<SpoSignInResult> CompletePasswordChangeAsync(Guid? tenantId, SpoPendingHandle pending, string newPassword,
        CancellationToken cancellationToken = default) =>
        Task.FromException<SpoSignInResult>(new NotSupportedException());

    /// <summary>Starts authenticator enrollment for the signed-in user of this context.</summary>
    /// <param name="context">The sealed context for the signed-in user.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    Task<SpoAuthenticatorEnrollment> BeginTotpEnrollmentAsync(SpoSecurityContext context, CancellationToken cancellationToken = default) =>
        Task.FromException<SpoAuthenticatorEnrollment>(new NotSupportedException());

    /// <summary>Starts authenticator enrollment after sign-in requires it.</summary>
    /// <param name="tenantId">The tenant ID. It is required in tenant mode.</param>
    /// <param name="pending">The sign-in continuation that requires enrollment.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    Task<SpoAuthenticatorEnrollment> BeginRequiredTotpEnrollmentAsync(Guid? tenantId, SpoPendingHandle pending,
        CancellationToken cancellationToken = default) =>
        Task.FromException<SpoAuthenticatorEnrollment>(new NotSupportedException());

    /// <summary>Confirms enrollment by accepting the first authenticator code and continues sign-in.</summary>
    /// <param name="tenantId">The tenant ID. It is required in tenant mode.</param>
    /// <param name="pending">The enrollment handle returned when authenticator enrollment began.</param>
    /// <param name="code">The first code generated by the newly enrolled authenticator.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    Task<SpoSignInResult> ConfirmTotpEnrollmentAsync(Guid? tenantId, SpoPendingHandle pending, string code, CancellationToken cancellationToken = default) =>
        Task.FromException<SpoSignInResult>(new NotSupportedException());

    /// <summary>Verifies an authenticator code for a pending second factor.</summary>
    /// <param name="tenantId">The tenant ID. It is required in tenant mode.</param>
    /// <param name="pending">The sign-in continuation that requires a second factor.</param>
    /// <param name="code">The current code from the user’s authenticator.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    Task<SpoSignInResult> CompleteWithTotpAsync(Guid? tenantId, SpoPendingHandle pending, string code, CancellationToken cancellationToken = default) =>
        Task.FromException<SpoSignInResult>(new NotSupportedException());

    /// <summary>Consumes a recovery code for a pending second factor.</summary>
    /// <param name="tenantId">The tenant ID. It is required in tenant mode.</param>
    /// <param name="pending">The sign-in continuation that requires a second factor.</param>
    /// <param name="code">One of the user’s unused recovery codes.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    Task<SpoSignInResult> CompleteWithRecoveryCodeAsync(Guid? tenantId, SpoPendingHandle pending, string code, CancellationToken cancellationToken = default) =>
        Task.FromException<SpoSignInResult>(new NotSupportedException());

    /// <summary>Replaces all recovery codes for the signed-in user and returns the codes and a fresh context when available.</summary>
    /// <remarks>
    /// Regeneration rotates the security stamp. The result carries the codes and a fresh context for the same user, tenant and company selection.
    /// If context issuance is refused or fails after the codes commit, the result still contains the codes and <see cref="SpoRecoveryCodesResult.Context"/>
    /// is null. Keep the codes private and ask the user to sign in again when the context is null.
    /// </remarks>
    /// <param name="context">The sealed context for the signed-in user.</param>
    /// <param name="cancellationToken">Cancels the operation before the replacement codes commit.</param>
    Task<SpoRecoveryCodesResult> RegenerateRecoveryCodesAsync(SpoSecurityContext context, CancellationToken cancellationToken = default) =>
        Task.FromException<SpoRecoveryCodesResult>(new NotSupportedException());

    /// <summary>Starts registration of a passkey for the user in this sealed context.</summary>
    /// <param name="context">The sealed context for the signed-in user.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    Task<SpoPasskeyRequest> BeginPasskeyRegistrationAsync(SpoSecurityContext context, CancellationToken cancellationToken = default) =>
        Task.FromException<SpoPasskeyRequest>(new NotSupportedException());

    /// <summary>Starts passkey registration from a sign-in that requires enrollment.</summary>
    /// <param name="tenantId">The tenant ID. It is required in tenant mode.</param>
    /// <param name="pending">The sign-in continuation that requires enrollment.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    Task<SpoPasskeyRequest> BeginRequiredPasskeyRegistrationAsync(Guid? tenantId, SpoPendingHandle pending, CancellationToken cancellationToken = default) =>
        Task.FromException<SpoPasskeyRequest>(new NotSupportedException());

    /// <summary>Completes registration in the tenant that issued the request. The result reports the stored credential separately from the session: on success its sign-in carries a context with the new security stamp.</summary>
    /// <param name="tenantId">The tenant ID. It is required in tenant mode.</param>
    /// <param name="pending">The registration handle returned when passkey registration began.</param>
    /// <param name="responseJson">The JSON registration response for this passkey request.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    Task<SpoPasskeyRegistrationResult> CompletePasskeyRegistrationAsync(Guid? tenantId, SpoPendingHandle pending, string responseJson, CancellationToken cancellationToken = default) =>
        Task.FromException<SpoPasskeyRegistrationResult>(new NotSupportedException());

    /// <summary>Starts a discoverable passkey sign-in for the tenant.</summary>
    /// <remarks>The source key is a stable opaque identifier supplied by the trusted host for request limiting.</remarks>
    /// <param name="tenantId">The tenant ID. It is required in tenant mode.</param>
    /// <param name="sourceKey">The trusted host’s stable opaque key for request limiting.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    Task<SpoPasskeyRequest> BeginPasskeySignInAsync(Guid? tenantId, string sourceKey, CancellationToken cancellationToken = default) =>
        Task.FromException<SpoPasskeyRequest>(new NotSupportedException());

    /// <summary>Starts a passkey assertion from a sign-in that requires a second factor.</summary>
    /// <param name="tenantId">The tenant ID. It is required in tenant mode.</param>
    /// <param name="pending">The sign-in continuation that requires a second factor.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    Task<SpoPasskeyRequest> BeginPasskeySecondFactorAsync(Guid? tenantId, SpoPendingHandle pending, CancellationToken cancellationToken = default) =>
        Task.FromException<SpoPasskeyRequest>(new NotSupportedException());

    /// <summary>Completes a discoverable or second-factor passkey assertion in the tenant that issued the request.</summary>
    /// <param name="tenantId">The tenant ID. It is required in tenant mode.</param>
    /// <param name="pending">The request handle returned when the passkey assertion began.</param>
    /// <param name="responseJson">The JSON assertion response for this passkey request.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    Task<SpoSignInResult> CompletePasskeySignInAsync(Guid? tenantId, SpoPendingHandle pending, string responseJson, CancellationToken cancellationToken = default) =>
        Task.FromException<SpoSignInResult>(new NotSupportedException());

    /// <summary>Seeds the roles defined in code (<see cref="SpoSecurityOptions.Roles"/>) into one tenant (card P1.F14.3, D-89).</summary>
    /// <param name="tenantId">The tenant; null without tenant mode. In tenant mode it is required, and the empty key is refused (<see cref="SpoSecurityException.IdentityInvalid"/>).</param>
    /// <param name="cancellationToken">Cancels the call before the write transaction commits.</param>
    /// <returns>A task that completes when the tenant's code-defined roles and their implied edges are those of the code.</returns>
    /// <remarks>
    /// <para>Call it at onboarding and before the first use of a tenant (card P1.F14.5 does so before it compiles a tenant's rules). Code wins: a missing role is made, a changed
    /// one replaced, a data role of the same name becomes the code role, a role the code no longer defines turns into a data role. It runs in a system ObjectSpace with the reason
    /// "security seed", in one transaction behind an exclusive lock of the tenant's security version row, so two instances that seed at once write once. A tenant that is already
    /// in step costs two reads and takes no lock. It also makes the tenant's version row. The model's data layer must allow the system ObjectSpace, and the service must have been
    /// made with the ObjectSpace factory (<see cref="SpoSecurityException.ServiceMisuse"/> otherwise). Works in both modes. Experimental (D-64).</para>
    /// </remarks>
    Task SeedRolesAsync(Guid? tenantId, CancellationToken cancellationToken = default);

    /// <summary>Lists the stored rules of one tenant that grant nothing, with the reason (card P1.F14.4).</summary>
    /// <param name="tenantId">The tenant; null without tenant mode. In tenant mode it is required.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>One entry per rule that cannot be read: criteria that do not parse, name an unknown field, type or context value or exceed depth 32 or 256 nodes; a class or field the model no
    /// longer has; operations that are none or unknown; a named operation outside the grammar. Empty when every rule can be read.</returns>
    /// <remarks>
    /// <para>Such a rule grants nothing: it is skipped when the rules are compiled, never widened. The entries name the table, the row and the role, never a value of the rule. Each entry is also
    /// traced (<c>SpoTraceEvent.SecurityRuleBroken</c>). It reads the tenant's rule tables in a system ObjectSpace with the reason "security rules" and works in both modes. The service must have been
    /// made with the ObjectSpace factory (<see cref="SpoSecurityException.ServiceMisuse"/> otherwise). Experimental (D-64).</para>
    /// </remarks>
    Task<IReadOnlyList<SpoRuleProblem>> CheckRulesAsync(Guid? tenantId, CancellationToken cancellationToken = default);

    /// <summary>Whether the context holds a named operation such as <c>invoices.post</c> (card P1.F14.4).</summary>
    /// <param name="context">A context this service sealed.</param>
    /// <param name="operation">The operation's name: at most 128 characters from <c>a-z 0-9 . _ -</c>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>True when a role the context holds (with implied roles; for the context's current company) has the operation, or is administrative. A name outside the grammar is never held.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="operation"/> is null.</exception>
    /// <exception cref="SpoSecurityException">The context was not sealed by this service (SPO1298), or the service has no ObjectSpace factory (SPO1299).</exception>
    /// <remarks>
    /// An external identity's role names that match no role of the tenant grant nothing. Answers from the compiled, cached permission set (card P1.F14.5).
    /// Experimental (D-64).
    /// </remarks>
    Task<bool> HasPermissionAsync(SpoSecurityContext context, string operation, CancellationToken cancellationToken = default);

#pragma warning disable RS0026 // card P1.F14.7: every async call takes an optional token; the overloads differ in a required parameter (Type vs SPOLiteObject), so no call is ambiguous
    /// <summary>Whether the context holds <paramref name="operation"/> on <paramref name="entityType"/> at the type level (card P1.F14.7).</summary>
    /// <param name="context">A context this service sealed.</param>
    /// <param name="operation">One or more operations to check.</param>
    /// <param name="entityType">The entity class.</param>
    /// <param name="cancellationToken">Cancels the call if the permission set needs to be compiled.</param>
    /// <returns>True when the compiled permission set for the context's current company grants every bit of <paramref name="operation"/> on the class (or a base class of it).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="entityType"/> is null.</exception>
    /// <exception cref="SpoSecurityException">The context was not sealed by this service (SPO1298), or the service has no ObjectSpace factory (SPO1299).</exception>
    /// <remarks>
    /// This checks the type grant. Use the object overload to evaluate row criteria. Unknown types or operations, empty operations,
    /// and operations other than read on a view return false. Permission resolution can check stored security state.
    /// </remarks>
    Task<bool> CanAsync(SpoSecurityContext context, SpoOperations operation, Type entityType, CancellationToken cancellationToken = default);

    /// <summary>Whether the context may perform <paramref name="operation"/> on <paramref name="obj"/>, evaluating rule criteria in memory (card P1.F14.7).</summary>
    /// <param name="context">A context this service sealed.</param>
    /// <param name="operation">One or more operations to check.</param>
    /// <param name="obj">The loaded or new entity object.</param>
    /// <param name="cancellationToken">Cancels the call if the permission set needs to be compiled.</param>
    /// <returns>True when the compiled permission set for the object's company (or the context's current company) grants every bit of <paramref name="operation"/> and its criteria match <paramref name="obj"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="obj"/> is null.</exception>
    /// <exception cref="SpoSecurityException">The context was not sealed by this service (SPO1298), or the service has no ObjectSpace factory (SPO1299).</exception>
    /// <remarks>
    /// The check uses the object's company scope and its current and original values where the operation requires both.
    /// Restoring an object that would also write changed fields checks the write grant as well.
    /// </remarks>
    Task<bool> CanAsync(SpoSecurityContext context, SpoOperations operation, SPOLiteObject obj, CancellationToken cancellationToken = default);
#pragma warning restore RS0026
}
