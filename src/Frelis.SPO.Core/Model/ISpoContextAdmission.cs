using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Core.Model;

/// <summary>
/// The security package's hold on the contexts of a model with security (cards P1.F14.2 and P1.F14.5, D-177). It is internal: the security
/// package registers one per <c>UseSecurity</c> call, and Core only asks it.
/// </summary>
/// <remarks>
/// <see cref="Admits"/> is asked when an ObjectSpace is created, with no database call. A system ObjectSpace has its own context and is not asked.
/// It never throws for a foreign context: it answers false, and the model refuses it with SPO1295. The two guard members are asked of an ObjectSpace
/// that is not a system ObjectSpace and has no remote server behind it: <see cref="RefreshAsync"/> at its first database call and <see cref="RecheckAsync"/>
/// inside every commit that has work.
/// </remarks>
internal interface ISpoContextAdmission
{
    /// <summary>Whether <paramref name="context"/> was sealed by the security service of this model.</summary>
    bool Admits(ISpoExecutionContext context);

    /// <summary>
    /// Before the ObjectSpace opens its connection for its first database call (card P1.F14.5): brings the ObjectSpace's knowledge of its context's
    /// permissions up to date, reading through connections of its own. A failure leaves the ObjectSpace unopened, so the next call asks again.
    /// </summary>
    /// <param name="space">The ObjectSpace; it must not be called.</param>
    /// <param name="model">The model of the ObjectSpace's data layer.</param>
    /// <param name="async">False on a synchronous call: the member must then complete without awaiting anything that is not complete.</param>
    /// <param name="cancellationToken">The call's token.</param>
    ValueTask RefreshAsync(ISpoObjectSpace space, SpoModel model, bool async, CancellationToken cancellationToken) => default;

    /// <summary>
    /// Inside the transaction of a commit that has work, before the write gates (card P1.F14.5): checks the context's knowledge against the stored security
    /// version under a shared row lock, and recompiles when it is older. May throw to refuse the commit.
    /// </summary>
    /// <param name="space">The committing ObjectSpace, inside a server hook's permissions: it may read and take row locks.</param>
    /// <param name="model">The model of the ObjectSpace's data layer.</param>
    /// <param name="rowLocks">Whether the provider keeps row locks (<c>GetForUpdate</c> with a lock mode works).</param>
    /// <param name="async">False on a synchronous commit.</param>
    /// <param name="cancellationToken">The commit's token.</param>
    ValueTask RecheckAsync(ISpoObjectSpace space, SpoModel model, bool rowLocks, bool async, CancellationToken cancellationToken) => default;

    /// <summary>
    /// Validates and requests a tenant key chain for local authentication storage. With <paramref name="schemaOnly"/> (the scaffolder) nothing is refused for
    /// a missing provider: the answer is whether the key tables belong to the schema.
    /// </summary>
    bool ConfigureSecurityKeys(bool hasTenantKeyProvider, bool schemaOnly = false) => false;

    /// <summary>Whether the security service has been created for this model's realm (card P1.F14.15).</summary>
    bool HasService => false;

    /// <summary>
    /// Seals a remote identity mapped by the middle tier (card P1.F14.15): external mode seals the mapped identity directly;
    /// built-in mode looks up the active user by key, ignores mapped roles, intersects allowed companies with the user's
    /// company assignments, and seals a context. Built-in mode refuses a missing or stale <paramref name="securityStamp"/>; external mode ignores it.
    /// </summary>
    ValueTask<SpoRemoteSealResult> SealRemoteAsync(string userId, Guid? tenantId, IReadOnlyCollection<string> roles,
        IReadOnlyCollection<Guid> allowedCompanies, IReadOnlyList<Guid> selectedCompanies, bool allowEmptyCompany,
        Guid? securityStamp, CancellationToken cancellationToken) => ValueTask.FromResult(default(SpoRemoteSealResult));

    /// <summary>Permits only a durable outcome status lookup (no rows) by an active identity that is administrator-locked or under a running temporary password lock. No execution context is issued. It does not check the security stamp: an administrator lock rotates the stamp, so the locked user's own token is stale by design.</summary>
    ValueTask<bool> CanReadLockedOutcomeAsync(string userId, Guid? tenantId, CancellationToken cancellationToken) => ValueTask.FromResult(false);
}

/// <summary>Result of sealing a mapped middle-tier identity through <see cref="ISpoContextAdmission.SealRemoteAsync"/> (card P1.F14.15).</summary>
internal readonly record struct SpoRemoteSealResult(ISpoExecutionContext? Context, bool CompanyNotAllowed = false);
