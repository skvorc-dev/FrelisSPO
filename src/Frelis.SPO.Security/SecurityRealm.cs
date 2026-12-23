using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Security.Passwords;

namespace Frelis.SPO.Security;

/// <summary>
/// The security of one model: the single object a <c>UseSecurity</c> call creates and registers with the model builder (D-177, card
/// P1.F14.2). It decides which contexts an ObjectSpace of the model takes: only those whose handle names this realm.
/// </summary>
/// <remarks>
/// Two models, or two builders, have two realms, so a context sealed for one is foreign to the other. A definition made twice from one
/// builder shares the realm, so a context stays valid for every model bound from it.
/// </remarks>
internal sealed class SecurityRealm(bool isExternal, IReadOnlyList<CodeRole> codeRoles, IReadOnlyList<CodeProtectedField> codeProtectedFields,
    TimeSpan refreshInterval, int cacheSize, SpoPasswordPolicy? passwordPolicy, PasswordHashSettings passwordHashSettings, SpoPasswordLogin? passwordLoginMode,
    SpoMfaRequirement? mfaRequirement, SpoExternalLoginMfa? externalMfa, PasskeyOptions? passkeys, bool removePasswordOnPasskey,
    Action<SpoSecurityContext, SpoSecurityContextItems>? contextItems) : ISpoContextAdmission, ISpoSecurityChangeSink, ISpoPermissionSnapshotProvider
{
    private const int AccessRead = 1;
    private const int AccessCreate = 2;
    private const int AccessUpdate = 4;
    private const int AccessDelete = 8;
    private const int AccessSearch = 16;

    /// <summary>Whether the model has <c>ExternalIdentity()</c>: contexts come from <c>CreateContext</c>, with no user table.</summary>
    internal bool IsExternal { get; } = isExternal;

    /// <summary>The roles the application defined in code, checked (card P1.F14.3).</summary>
    internal IReadOnlyList<CodeRole> CodeRoles { get; } = codeRoles;

    /// <summary>The fields the code protects (card P1.F14.4).</summary>
    internal IReadOnlyList<CodeProtectedField> CodeProtectedFields { get; } = codeProtectedFields;

    /// <summary>How long what this instance knows of a tenant's version or a user's stamp is trusted before it is read again (card P1.F14.5).</summary>
    internal TimeSpan RefreshInterval { get; } = refreshInterval;

    /// <summary>The most compiled permission sets the cache keeps.</summary>
    internal int CacheSize { get; } = cacheSize;

    internal Action<SpoSecurityContext, SpoSecurityContextItems>? ContextItems { get; } = contextItems;

    internal SpoMfaRequirement MfaRequirement { get; } = mfaRequirement ?? SpoMfaRequirement.Off;

    internal SpoExternalLoginMfa ExternalMfaMode { get; } = externalMfa ?? SpoExternalLoginMfa.TenantChooses;

    internal PasskeyOptions? Passkeys { get; } = passkeys;
    internal bool RemovePasswordOnPasskey { get; } = removePasswordOnPasskey;

    public bool ConfigureSecurityKeys(bool hasTenantKeyProvider, bool schemaOnly = false)
    {
        if (IsExternal)
            return false;
        // A scaffold reads the schema, not the runtime: the tables a required factor needs stay in it, and the missing provider is refused at activation.
        if (schemaOnly)
            return hasTenantKeyProvider || MfaRequirement != SpoMfaRequirement.Off;
        if (!hasTenantKeyProvider && MfaRequirement != SpoMfaRequirement.Off)
            throw SpoSecurityException.MfaKeys();
        return hasTenantKeyProvider;
    }

    internal SpoPasswordLogin PasswordLoginMode { get; } = passwordLoginMode
        ?? (passwordPolicy is null ? SpoPasswordLogin.Disabled : SpoPasswordLogin.Enabled);
    internal bool EnforcesPrimaryFactors { get; } = passwordPolicy is not null || passwordLoginMode is not null;
    internal SpoPasswordPolicy? PasswordPolicy { get; } = passwordPolicy;

    internal PasswordHashSettings PasswordHashSettings { get; } = passwordHashSettings;

    internal PasswordHasher? Passwords { get; set; } = passwordPolicy is null ? null : new PasswordHasher(passwordHashSettings);

    // A built-in realm without password setup still takes a bounded dummy path for password sign-in attempts.
    private readonly PasswordHasher? dummyPasswordVerifier = !isExternal && passwordPolicy is null ? new PasswordHasher(passwordHashSettings) : null;

    internal PasswordHasher SignInPasswordVerifier => Passwords ?? dummyPasswordVerifier!;


    /// <summary>The state of the security service made last for this realm (card P1.F14.5); null before <see cref="SpoSecurity.Create"/>.</summary>
    internal SecurityRuntime? Runtime { get; set; }

    /// <summary>The security service made last for this realm (card P1.F14.15); null before <see cref="SpoSecurity.Create"/>.</summary>
    internal SecurityService? Service { get; set; }

    /// <inheritdoc />
    public bool HasService => Service is not null;

    /// <inheritdoc />
    public ValueTask<SpoRemoteSealResult> SealRemoteAsync(string userId, Guid? tenantId, IReadOnlyCollection<string> roles,
        IReadOnlyCollection<Guid> allowedCompanies, IReadOnlyList<Guid> selectedCompanies, bool allowEmptyCompany,
        Guid? securityStamp, CancellationToken cancellationToken) =>
        Service is { } service
            ? service.SealRemoteAsync(userId, tenantId, roles, allowedCompanies, selectedCompanies, allowEmptyCompany, securityStamp, cancellationToken)
            : ValueTask.FromResult(default(SpoRemoteSealResult));

    /// <inheritdoc />
    public ValueTask<bool> CanReadLockedOutcomeAsync(string userId, Guid? tenantId, CancellationToken cancellationToken) =>
        Service is { } service ? service.CanReadLockedOutcomeAsync(userId, tenantId, cancellationToken) : ValueTask.FromResult(false);

    /// <inheritdoc />
    public ValueTask RefreshAsync(ISpoObjectSpace space, SpoModel model, bool async, CancellationToken cancellationToken) =>
        // No runtime means no service was made, so nothing can read the rules: the ObjectSpace holds no knowledge, and what asks for it grants nothing.
        Runtime is { } runtime ? runtime.RefreshAsync(space, async, cancellationToken) : default;

    /// <inheritdoc />
    public ValueTask RecheckAsync(ISpoObjectSpace space, SpoModel model, bool rowLocks, bool async, CancellationToken cancellationToken) =>
        Runtime is { } runtime ? runtime.RecheckAsync(space, model, rowLocks, async, cancellationToken) : default;

    /// <inheritdoc />
    public void SecurityDataChanged(Guid? tenantId, IReadOnlyList<EntityMetadata> types)
    {
        if (types.Any(type => !SecurityQueryFilter.IsSignInState(type)))
            Runtime?.Changed(tenantId, types);
    }

    /// <inheritdoc />
    public bool Admits(ISpoExecutionContext context) => context is SpoSecurityContext sealedContext && ReferenceEquals(sealedContext.Handle.Realm, this);

    /// <inheritdoc />
    public long? ObservedSecurityVersion(ISpoExecutionContext context) =>
        Runtime is { } runtime && Admits(context) ? runtime.ObservedVersion(context.TenantId) : null;

    /// <inheritdoc />
    public async ValueTask<SpoRemotePermissions> GetPermissionsAsync(ISpoExecutionContext context, IReadOnlyList<(Guid EntityId, int AccessMask)> exposed,
        CancellationToken cancellationToken)
    {
        if (context is not SpoSecurityContext sealedContext || !Admits(sealedContext) || Runtime is not { } runtime)
            throw new SpoExecutionContextException(SpoExecutionContextKind.NotSealed);

        var knowledge = await runtime.KnowAsync(sealedContext, true, cancellationToken).ConfigureAwait(false);
        var current = knowledge.For(sealedContext.CurrentCompanyId);
        var activeSets = knowledge.Sets.Values.ToList();
        var entities = new List<SpoRemoteEntityPermissions>(exposed.Count);

        foreach (var (entityId, mask) in exposed)
        {
            var protectedFields = new List<SpoRemoteFieldRestriction>();
            if (activeSets.Count > 0)
            {
                foreach (var fieldNumber in runtime.Model.FieldNumbersOf(entityId))
                {
                    if (!activeSets.Any(s => s.IsProtected(entityId, fieldNumber)))
                        continue;
                    var readDenied = activeSets.Any(s => !s.FieldAllowed(entityId, fieldNumber, SpoOperations.Read));
                    var writeDenied = activeSets.Any(s => !s.FieldAllowed(entityId, fieldNumber, SpoOperations.Write));
                    if (readDenied || writeDenied)
                        protectedFields.Add(new SpoRemoteFieldRestriction { Field = fieldNumber, ReadDenied = readDenied, WriteDenied = writeDenied });
                }
            }

            entities.Add(new SpoRemoteEntityPermissions
            {
                Entity = entityId,
                Read = CombineGrant(activeSets, entityId, SpoOperations.Read, (mask & AccessRead) != 0),
                Create = (mask & AccessCreate) != 0 && current is not null ? current.GrantFor(entityId, SpoOperations.Create) : SpoRemoteGrant.Denied,
                Update = CombineGrant(activeSets, entityId, SpoOperations.Write, (mask & AccessUpdate) != 0),
                Delete = CombineGrant(activeSets, entityId, SpoOperations.Delete, (mask & AccessDelete) != 0),
                Search = CombineGrant(activeSets, entityId, SpoOperations.Read, (mask & (AccessRead | AccessSearch)) == (AccessRead | AccessSearch)),
                ProtectedFields = protectedFields,
            });
        }

        return new SpoRemotePermissions
        {
            SecurityVersion = knowledge.Version,
            Administrative = current?.Administrative ?? false,
            Entities = entities,
            Operations = current is null ? [] : current.NamedOperations.Order(StringComparer.Ordinal).ToList(),
        };
    }

    private static SpoRemoteGrant CombineGrant(List<EffectivePermissions> sets, Guid entityId, SpoOperations operation, bool allowlistAllows)
    {
        if (!allowlistAllows || sets.Count == 0)
            return SpoRemoteGrant.Denied;
        var all = true;
        var none = true;
        foreach (var set in sets)
        {
            var grant = set.GrantFor(entityId, operation);
            if (grant != SpoRemoteGrant.AllRows)
                all = false;
            if (grant != SpoRemoteGrant.Denied)
                none = false;
        }
        return all ? SpoRemoteGrant.AllRows : none ? SpoRemoteGrant.Denied : SpoRemoteGrant.SomeRows;
    }
}
