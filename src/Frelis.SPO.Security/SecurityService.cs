using System.Collections.Frozen;
using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>The security service of one model (D-177, card P1.F14.2): seals external identities and built-in users into <see cref="SpoSecurityContext"/>.</summary>
/// <remarks>It holds no state beyond the realm and the mode flags of its model; every context carries its own handle. Safe to share between threads.</remarks>
internal sealed class SecurityService(SecurityRealm realm, bool tenantMode, bool companyMode, ISpoObjectSpaceFactory? factory, ISpoTrace? trace, RuleModel model,
    SecurityRuntime? runtime = null, SpoModelDefinition? definition = null) : ISpoSecurity
{
    private static readonly SpoOperations[] SingleOperations =
        [SpoOperations.Read, SpoOperations.Create, SpoOperations.Write, SpoOperations.Delete, SpoOperations.Restore, SpoOperations.Purge, SpoOperations.Navigate];

    // The "by" columns hold the user as text of at most this many characters (D-88).
    private const int MaxUserIdLength = 250;

    private readonly Lazy<SpoModel>? evaluationModel = definition is { } modelDefinition ? new(() => modelDefinition.BindRemote()) : null;

    /// <inheritdoc />
    public SpoSecurityContext CreateContext(SpoExternalIdentity identity) => CreateContext(identity, null);

    /// <inheritdoc />
    public SpoSecurityContext CreateContext(SpoExternalIdentity identity, Guid? companyId, IEnumerable<Guid>? activeCompanyIds = null) =>
        AddLocalItems(CreateExternalBaseContext(identity).WithInitialCompanies(companyId, activeCompanyIds));

    private SpoSecurityContext CreateExternalBaseContext(SpoExternalIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (!realm.IsExternal)
            throw SpoSecurityException.WrongMode(external: false);
        if (string.IsNullOrWhiteSpace(identity.UserId) || identity.UserId.Length > MaxUserIdLength)
            throw SpoSecurityException.InvalidIdentity(nameof(SpoExternalIdentity.UserId));
        var tenant = CheckTenant(identity.TenantId);
        var roles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in identity.Roles ?? [])
        {
            if (string.IsNullOrWhiteSpace(role))
                throw SpoSecurityException.InvalidIdentity(nameof(SpoExternalIdentity.Roles));
            roles.Add(role);
        }
        var companies = CheckCompanies(identity.AllowedCompanyIds ?? []);
        var perCompany = CheckCompanyRoles(identity.CompanyRoles, companies);
        var handle = new SecurityContextHandle(realm, identity.UserId, null, null, tenant, companies, roles.ToFrozenSet(StringComparer.Ordinal), perCompany);
        return new SpoSecurityContext(handle, null, FrozenSet<Guid>.Empty);
    }

    /// <inheritdoc />
    public async Task<SpoSecurityContext> CreateContextAsync(Guid? tenantId, Guid userKey, Guid securityStamp, Guid? companyId = null,
        IEnumerable<Guid>? activeCompanyIds = null, CancellationToken cancellationToken = default)
    {
        if (realm.IsExternal)
            throw SpoSecurityException.WrongMode(external: true);
        var tenant = CheckTenant(tenantId);
        // A key or stamp that is the empty Guid names nobody; the answer is the same as for any other user that cannot be given a context.
        if (userKey == Guid.Empty || securityStamp == Guid.Empty)
            throw SpoSecurityException.ContextDenied();
        var scope = tenant is { } t ? SpoTenantScope.ForTenant(t) : default;
        FrozenSet<Guid> allowed;
        // factory is not null: SpoSecurity.Create refuses a built-in model without one.
        await using (var space = factory!.CreateSystemObjectSpace("security context", scope))
        {
            var user = await SecurityRuntime.ReadLiveUserAsync(space, userKey, async: true, cancellationToken).ConfigureAwait(false);
            // Unknown, inactive and stale all end in one answer, and the stamp is compared in fixed time.
            // A temporary password lock is not asked here: anyone who knows the name can cause it, so it blocks new password sign-ins only.
            if (user is null || !user.Active || user.Locked == true || !StampMatches(user.Stamp, securityStamp))
                throw SpoSecurityException.ContextDenied();
            allowed = await ReadAllowedCompaniesAsync(space, userKey, cancellationToken).ConfigureAwait(false);
        }
        var handle = new SecurityContextHandle(realm, userKey.ToString("D"), userKey, securityStamp, tenant, allowed, FrozenSet<string>.Empty);
        var context = new SpoSecurityContext(handle, null, FrozenSet<Guid>.Empty);
        return AddLocalItems(context.WithInitialCompanies(companyId, activeCompanyIds));
    }

    private async ValueTask<FrozenSet<Guid>> ReadAllowedCompaniesAsync(ISpoObjectSpace space, Guid user, CancellationToken cancellationToken)
    {
        if (!companyMode)
            return FrozenSet<Guid>.Empty;
        var companies = await space.Query<SpoUserCompany>().Where(c => c.User.Id == user).Select(c => c.Company)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return CheckCompanies(companies, fromStore: true);
    }

    private SpoSecurityContext AddLocalItems(SpoSecurityContext context)
    {
        if (realm.ContextItems is not { } configure)
            return context;

        var items = new SpoSecurityContextItems();
        try
        {
            configure(context, items);
            var frozen = items.Freeze();
            return frozen.Count == 0 ? context : context.WithItems(frozen);
        }
        finally
        {
            items.Close();
        }
    }

    public Task<SpoSignInResult> SignInWithPasswordAsync(Guid? tenantId, string userName, string password, CancellationToken cancellationToken = default) =>
        CreateSignIn().PasswordAsync(CheckTenant(tenantId), userName, password, cancellationToken);

    public Task<SpoSignInResult> SignInWithExternalAsync(Guid? tenantId, string provider, string subjectId, CancellationToken cancellationToken = default) =>
        CreateSignIn().ExternalAsync(CheckTenant(tenantId), provider, subjectId, cancellationToken);

    public Task<SpoSignInResult> CompletePasswordChangeAsync(Guid? tenantId, SpoPendingHandle pending, string newPassword,
        CancellationToken cancellationToken = default) =>
        CreateSignIn().CompletePasswordAsync(CheckTenant(tenantId), pending, newPassword, cancellationToken);

    public Task<SpoAuthenticatorEnrollment> BeginTotpEnrollmentAsync(SpoSecurityContext context, CancellationToken cancellationToken = default) =>
        CreateSignIn().BeginEnrollmentAsync(context, cancellationToken);

    public Task<SpoAuthenticatorEnrollment> BeginRequiredTotpEnrollmentAsync(Guid? tenantId, SpoPendingHandle pending,
        CancellationToken cancellationToken = default) =>
        CreateSignIn().BeginEnrollmentAsync(CheckTenant(tenantId), pending, cancellationToken);

    public Task<SpoSignInResult> ConfirmTotpEnrollmentAsync(Guid? tenantId, SpoPendingHandle pending, string code,
        CancellationToken cancellationToken = default) =>
        CreateSignIn().CompleteSecondFactorAsync(CheckTenant(tenantId), pending, code, SignInService.FactorMethod.Enrollment, cancellationToken);

    public Task<SpoSignInResult> CompleteWithTotpAsync(Guid? tenantId, SpoPendingHandle pending, string code,
        CancellationToken cancellationToken = default) =>
        CreateSignIn().CompleteSecondFactorAsync(CheckTenant(tenantId), pending, code, SignInService.FactorMethod.Totp, cancellationToken);

    public Task<SpoSignInResult> CompleteWithRecoveryCodeAsync(Guid? tenantId, SpoPendingHandle pending, string code,
        CancellationToken cancellationToken = default) =>
        CreateSignIn().CompleteSecondFactorAsync(CheckTenant(tenantId), pending, code, SignInService.FactorMethod.Recovery, cancellationToken);

    public Task<SpoRecoveryCodesResult> RegenerateRecoveryCodesAsync(SpoSecurityContext context, CancellationToken cancellationToken = default) =>
        CreateSignIn().RegenerateRecoveryAsync(context, cancellationToken);

    public Task<SpoPasskeyRequest> BeginPasskeyRegistrationAsync(SpoSecurityContext context, CancellationToken cancellationToken = default) =>
        CreateSignIn().BeginPasskeyRegistrationAsync(context, cancellationToken);

    public Task<SpoPasskeyRequest> BeginRequiredPasskeyRegistrationAsync(Guid? tenantId, SpoPendingHandle pending, CancellationToken cancellationToken = default) =>
        CreateSignIn().BeginRequiredPasskeyRegistrationAsync(CheckTenant(tenantId), pending, cancellationToken);

    public Task<SpoPasskeyRegistrationResult> CompletePasskeyRegistrationAsync(Guid? tenantId, SpoPendingHandle pending, string responseJson,
        CancellationToken cancellationToken = default) =>
        CreateSignIn().CompletePasskeyRegistrationAsync(CheckTenant(tenantId), pending, responseJson, cancellationToken);

    public Task<SpoPasskeyRequest> BeginPasskeySignInAsync(Guid? tenantId, string sourceKey, CancellationToken cancellationToken = default) =>
        CreateSignIn().BeginPasskeySignInAsync(CheckTenant(tenantId), sourceKey, cancellationToken);

    public Task<SpoPasskeyRequest> BeginPasskeySecondFactorAsync(Guid? tenantId, SpoPendingHandle pending, CancellationToken cancellationToken = default) =>
        CreateSignIn().BeginPasskeySecondFactorAsync(CheckTenant(tenantId), pending, cancellationToken);

    public Task<SpoSignInResult> CompletePasskeySignInAsync(Guid? tenantId, SpoPendingHandle pending, string responseJson,
        CancellationToken cancellationToken = default) =>
        CreateSignIn().CompletePasskeySignInAsync(CheckTenant(tenantId), pending, responseJson, cancellationToken);

    private TimeProvider SignInClock => runtime?.Time ?? definition?.Options.TimeProvider ?? TimeProvider.System;

    private SignInService CreateSignIn() =>
        realm.IsExternal || factory is null ? throw SpoSecurityException.WrongMode(external: true) : new(this, realm, factory, SignInClock);

    public Task SeedRolesAsync(Guid? tenantId, CancellationToken cancellationToken = default)
    {
        if (factory is null)
            throw SpoSecurityException.SeedNeedsFactory();
        var tenant = CheckTenant(tenantId);
        return new RoleSeeder(realm, factory, model).SeedAsync(tenant, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SpoRuleProblem>> CheckRulesAsync(Guid? tenantId, CancellationToken cancellationToken = default)
    {
        if (factory is null)
            throw SpoSecurityException.RulesNeedFactory();
        var tenant = CheckTenant(tenantId);
        var scope = tenant is { } t ? SpoTenantScope.ForTenant(t) : default;
        RuleData data;
        await using (var space = factory.CreateSystemObjectSpace("security rules", scope))
            data = await RuleData.LoadAsync(space, cancellationToken).ConfigureAwait(false);
        var problems = new RuleChecker(model).Problems(data);
        foreach (var problem in problems)
            TraceBroken(problem);
        return problems;
    }

    /// <inheritdoc />
    public Task<bool> HasPermissionAsync(SpoSecurityContext context, string operation, CancellationToken cancellationToken = default) =>
        HasPermissionCoreAsync(context, operation, async: true, cancellationToken).AsTask();

    internal bool HasPermission(SpoSecurityContext context, string operation, CancellationToken cancellationToken) =>
        HasPermissionCoreAsync(context, operation, async: false, cancellationToken).GetAwaiter().GetResult();

    private async ValueTask<bool> HasPermissionCoreAsync(SpoSecurityContext context, string operation, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(operation);
        if (!OperationNames.IsValid(operation))
            return false;
        if (!realm.Admits(context))
            throw SpoSecurityException.ContextDenied();
        if (runtime is null)
            throw SpoSecurityException.SeedNeedsFactory();
        // From the compiled set (card P1.F14.5); a built-in user whose stamp or active flag changed is refused as an ObjectSpace's first call is.
        var knowledge = await runtime.KnowAsync(context, async, cancellationToken).ConfigureAwait(false);
        return knowledge.For(context.CurrentCompanyId)?.HasOperation(operation) ?? false;
    }

    /// <inheritdoc />
    public async Task<bool> CanAsync(SpoSecurityContext context, SpoOperations operation, Type entityType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(entityType);
        if (!realm.Admits(context))
            throw SpoSecurityException.ContextDenied();
        if (runtime is null)
            throw SpoSecurityException.SeedNeedsFactory();
        if (operation == SpoOperations.None || (operation & ~SpoOperations.All) != 0)
            return false;
        // A view can only be read, whatever an administrative role would otherwise hold.
        if (model.IdOf(entityType) is not { } entityId || (operation != SpoOperations.Read && model.ViewOf(entityId) is not null))
            return false;
        var knowledge = await runtime.KnowAsync(context, true, cancellationToken).ConfigureAwait(false);
        var company = companyMode ? context.CurrentCompanyId : null;
        return knowledge.For(company) is { } set && Allows(set, entityId, operation);
    }

    /// <inheritdoc />
    public async Task<bool> CanAsync(SpoSecurityContext context, SpoOperations operation, SPOLiteObject obj, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(obj);
        if (!realm.Admits(context))
            throw SpoSecurityException.ContextDenied();
        if (runtime is null)
            throw SpoSecurityException.SeedNeedsFactory();
        if (operation == SpoOperations.None || (operation & ~SpoOperations.All) != 0)
            return false;
        var entityType = obj.GetType();
        if (model.IdOf(entityType) is not { } entityId)
            return false;

        var ownerSpace = obj.SpoOwner as SpoObjectSpace;
        if ((operation & SpoOperations.Restore) != 0 && ownerSpace?.RestoreWritesOtherFields(obj) == true)
            operation |= SpoOperations.Write;
        var spoModel = ownerSpace?.Model ?? evaluationModel?.Value;
        if (spoModel?.FindEntity(entityType) is not { } info)
            return false;

        Guid? company = null;
        if (companyMode)
        {
            company = info.Table.CompanyColumn is not null && ownerSpace is not null
                ? await ownerSpace.GetCompanyOfAsync(obj, cancellationToken).ConfigureAwait(false)
                : context.CurrentCompanyId;
        }

        var knowledge = await runtime.KnowAsync(context, true, cancellationToken).ConfigureAwait(false);
        if (knowledge.For(company) is not { } set || !Allows(set, entityId, operation))
            return false;
        if (set.Administrative)
            return true;

        if ((operation & SpoOperations.Read) != 0 && !MatchesRead(set, entityId, obj, context, company, info, spoModel))
            return false;

        var isNew = ownerSpace is null || ownerSpace.IsNewObject(obj);
        foreach (var single in SingleOperations)
        {
            if (single == SpoOperations.Read || (operation & single) != single)
                continue;
            var filter = set.FilterFor(entityId, single);
            if (SpoFilter.False.Equals(filter))
                return false;
            if (filter is null)
                continue;
            if (FilterEvaluator.CollectionOf(filter) is { } collection)
                throw SpoQueryNotSupportedException.ForOperator(collection);
            var evaluator = FilterEvaluator.Create(filter, info, spoModel.FindEntity);
            if (single is SpoOperations.Write or SpoOperations.Restore)
            {
                if (!isNew && !evaluator.Matches(obj, context, original: true, company: company))
                    return false;
                if (!MatchesNew(ownerSpace, evaluator, filter, obj, context, insert: false, company))
                    return false;
            }
            else if (single is SpoOperations.Delete or SpoOperations.Purge)
            {
                if (!evaluator.Matches(obj, context, original: !isNew, company: company))
                    return false;
            }
            else if (single == SpoOperations.Create)
            {
                if (!MatchesNew(ownerSpace, evaluator, filter, obj, context, insert: true, company))
                    return false;
            }
            else if (!evaluator.Matches(obj, context, original: false, company: company))
                return false;
        }

        // If the object is tracked with unsaved property changes, check write grants on changed protected fields so CanAsync agrees with the gate.
        if (ownerSpace is not null && (operation & (SpoOperations.Create | SpoOperations.Write | SpoOperations.Restore)) != 0)
        {
            var slots = info.Slots(obj);
            for (var c = 0; c < info.ColumnProperties.Count; c++)
            {
                var slot = slots[c];
                if (slot < 0 || !obj.SpoIsChanged(slot))
                    continue;
                var prop = info.ColumnProperties[c];
                if (BaseFieldNumbers.IsSystem(prop.Number) || string.Equals(prop.ClrName, "Id", StringComparison.Ordinal))
                    continue;
                if (!set.FieldAllowed(entityId, BaseFieldNumbers.Declared(prop.Number), SpoOperations.Write))
                    return false;
            }
        }

        return true;
    }

    private bool Allows(EffectivePermissions set, Guid entityId, SpoOperations operation)
    {
        if ((operation & SpoOperations.Read) == 0 || model.ViewOf(entityId) is not null)
            return set.Allows(entityId, operation);

        var other = operation & ~SpoOperations.Read;
        if (other != SpoOperations.None && !set.Allows(entityId, other))
            return false;
        foreach (var ancestor in model.AncestorsOrSelf(entityId))
            if (model.MetadataOf(ancestor) is not { } type || !SecurityQueryFilter.AllowsRead(type, set, AllowsManagementRead(type)))
                return false;
        return true;
    }

    private bool MatchesRead(EffectivePermissions set, Guid entityId, SPOLiteObject obj, SpoSecurityContext context, Guid? company,
        EntityInfo info, SpoModel spoModel)
    {
        foreach (var ancestor in model.AncestorsOrSelf(entityId))
        {
            var filter = model.MetadataOf(ancestor) is { } type
                ? SecurityQueryFilter.ReadFilter(type, set, AllowsManagementRead(type))
                : set.FilterFor(ancestor, SpoOperations.Read);
            if (SpoFilter.False.Equals(filter))
                return false;
            if (filter is null)
                continue;
            if (FilterEvaluator.CollectionOf(filter) is { } collection)
                throw SpoQueryNotSupportedException.ForOperator(collection);
            if (!FilterEvaluator.Create(filter, info, spoModel.FindEntity).Matches(obj, context, company: company))
                return false;
        }
        return true;
    }

    private bool AllowsManagementRead(EntityMetadata type) => !companyMode || !type.CompanyOwned;

    private static bool MatchesNew(SpoObjectSpace? ownerSpace, FilterEvaluator evaluator, SpoFilter filter, SPOLiteObject obj, ISpoExecutionContext context,
        bool insert, Guid? company) =>
        ownerSpace is not null
            ? ownerSpace.EvaluateFilterAsWritten(filter, obj, insert, company)
            : evaluator.Matches(obj, context, original: false, company: company);

    /// <summary>The readable rules of the roles the context holds for a company (card P1.F14.4); card P1.F14.5 compiles, merges and caches them.</summary>
    internal async Task<RuleSet> LoadRuleSetAsync(SpoSecurityContext context, Guid? companyId = null, CancellationToken cancellationToken = default)
    {
        var held = await ResolveRolesAsync(context, companyId, cancellationToken).ConfigureAwait(false);
        var scope = context.TenantId is { } tenant ? SpoTenantScope.ForTenant(tenant) : default;
        RuleData data;
        // factory is not null: ResolveRolesAsync refused a service without one.
        await using (var space = factory!.CreateSystemObjectSpace("security rules", scope))
            data = await RuleData.LoadAsync(space, cancellationToken).ConfigureAwait(false);
        return RuleSet.Create(data, model, held);
    }

    // A trace never changes what a call returns (see ISpoTrace); the entry names the reason, the table and the role, never a value of the rule.
    private void TraceBroken(SpoRuleProblem problem)
    {
        if (trace is not { } sink)
            return;
        var role = string.Concat((problem.RoleName ?? string.Empty).Where(static c => !char.IsControl(c)));
        try
        {
            if (sink.IsActive)
                sink.Message(SpoTraceEvent.SecurityRuleBroken, SecurityMessages.TraceRuleBroken(problem.Kind.ToString(), problem.Table, role.Length > 250 ? role[..250] : role));
        }
#pragma warning disable CA1031 // a trace never changes what a call returns (see ISpoTrace)
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>
    /// Reports that an after-commit hook (a security change sink of the host) threw after a security change was committed. The trace names the number of
    /// failures and their exception types, never a message; it never changes what the call returns (see <see cref="ISpoTrace"/>).
    /// </summary>
    internal void TraceAfterCommitFailed(SpoAfterCommitException failure)
    {
        if (trace is not { } sink)
            return;
        try
        {
            if (sink.IsActive)
                sink.Message(SpoTraceEvent.SecurityChangeSinkFailed,
                    SecurityMessages.TraceChangeSinkFailed(failure.InnerExceptions.Count, string.Join(", ", failure.InnerExceptions.Select(static e => e.GetType().Name).Distinct())));
        }
#pragma warning disable CA1031 // a trace never changes what a call returns (see ISpoTrace)
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>The roles the context holds for a company, from the tenant's data (card P1.F14.3); card P1.F14.5 compiles the rules over it.</summary>
    internal Task<ResolvedRoles> ResolveRolesAsync(SpoSecurityContext context, Guid? companyId = null, CancellationToken cancellationToken = default) =>
        factory is null ? throw SpoSecurityException.SeedNeedsFactory() : new RoleResolver(realm, factory, trace).ResolveAsync(context, companyId, cancellationToken);

    // The tenant is required in tenant mode and means nothing without it; an empty key is never a tenant.
    private Guid? CheckTenant(Guid? tenantId)
    {
        if (tenantId == Guid.Empty || (tenantMode && tenantId is null))
            throw SpoSecurityException.InvalidIdentity(nameof(SpoExternalIdentity.TenantId));
        return tenantMode ? tenantId : null;
    }

    // Companies without company mode would let a company value into security rows of a model that has none (SPO1293), so they are refused.
    // A row of the store with the empty key is the model without company mode; it names no company and is dropped.
    private FrozenSet<Guid> CheckCompanies(IEnumerable<Guid> companies, bool fromStore = false)
    {
        var set = new HashSet<Guid>();
        foreach (var company in companies)
        {
            if (fromStore && company == Guid.Empty)
                continue;
            if (company == Guid.Empty || !companyMode)
                throw SpoSecurityException.InvalidIdentity(nameof(SpoExternalIdentity.AllowedCompanyIds));
            set.Add(company);
        }
        return set.ToFrozenSet();
    }

    // D-178 (2): a company's roles are exactly its entry; every key is a company the identity may use and every name is a name.
    private static FrozenDictionary<Guid, FrozenSet<string>>? CheckCompanyRoles(IReadOnlyDictionary<Guid, IReadOnlyCollection<string>>? map, FrozenSet<Guid> allowed)
    {
        if (map is null)
            return null;
        var checkedMap = new Dictionary<Guid, FrozenSet<string>>();
        foreach (var (company, names) in map)
        {
            if (!allowed.Contains(company) || names is null || names.Any(string.IsNullOrWhiteSpace))
                throw SpoSecurityException.InvalidIdentity(nameof(SpoExternalIdentity.CompanyRoles));
            checkedMap[company] = names.ToFrozenSet(StringComparer.Ordinal);
        }
        return checkedMap.ToFrozenDictionary();
    }

    /// <summary>Seals a mapped middle-tier identity for this model's realm (card P1.F14.15).</summary>
    internal async ValueTask<Core.Model.SpoRemoteSealResult> SealRemoteAsync(string userId, Guid? tenantId, IReadOnlyCollection<string> roles,
        IReadOnlyCollection<Guid> allowedCompanies, IReadOnlyList<Guid> selectedCompanies, bool allowEmptyCompany,
        Guid? securityStamp, CancellationToken cancellationToken)
    {
        if (realm.IsExternal)
            return SealRemoteExternal(userId, tenantId, roles, allowedCompanies, selectedCompanies, allowEmptyCompany);
        return await SealRemoteBuiltInAsync(userId, tenantId, allowedCompanies, selectedCompanies, allowEmptyCompany, securityStamp, cancellationToken).ConfigureAwait(false);
    }

    private Core.Model.SpoRemoteSealResult SealRemoteExternal(string userId, Guid? tenantId, IReadOnlyCollection<string> roles,
        IReadOnlyCollection<Guid> allowedCompanies, IReadOnlyList<Guid> selectedCompanies, bool allowEmptyCompany)
    {
        try
        {
            IReadOnlyCollection<Guid> effectiveAllowed;
            if (!companyMode)
                effectiveAllowed = [];
            else if (allowEmptyCompany && selectedCompanies.Count > 0)
                effectiveAllowed = [.. allowedCompanies.Union(selectedCompanies)];
            else
                effectiveAllowed = allowedCompanies;

            var ctx = CreateExternalBaseContext(new SpoExternalIdentity
            {
                UserId = userId,
                TenantId = tenantMode ? tenantId : null,
                Roles = roles,
                AllowedCompanyIds = effectiveAllowed,
            });
            if (companyMode && selectedCompanies.Count > 0)
            {
                ctx = ctx.WithCompany(selectedCompanies[0]);
                if (selectedCompanies.Count > 1)
                    ctx = ctx.WithActiveCompanies(selectedCompanies);
            }
            return new(ctx);
        }
        catch (SpoSecurityException ex) when (ex.Code == SpoSecurityException.CompanyNotAllowed)
        {
            return new(null, CompanyNotAllowed: true);
        }
        catch (SpoSecurityException)
        {
            return default;
        }
    }

    internal async ValueTask<bool> CanReadLockedOutcomeAsync(string userId, Guid? tenantId, CancellationToken cancellationToken)
    {
        if (realm.IsExternal || factory is null || !Guid.TryParse(userId, out var userKey) || userKey == Guid.Empty)
            return false;
        Guid? tenant;
        try
        {
            tenant = CheckTenant(tenantMode ? tenantId : null);
        }
        catch (SpoSecurityException)
        {
            return false;
        }
        var scope = tenant is { } t ? SpoTenantScope.ForTenant(t) : default;
        await using var space = factory.CreateSystemObjectSpace("security outcome status", scope);
        // An administrator lock: settling earlier work needs no execution context, and the lock keeps refusing every new one.
        var account = await space.Query<SpoUser>().Where(user => user.Id == userKey && user.IsActive)
            .Select(user => new UserLockRow(user.IsLocked)).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        // The stamp is not checked here: the administrator lock itself rotates it, so the locked user's token is stale by design.
        return account?.IsLocked == true;
    }

    private async Task<Core.Model.SpoRemoteSealResult> SealRemoteBuiltInAsync(string userId, Guid? tenantId,
        IReadOnlyCollection<Guid> allowedCompanies, IReadOnlyList<Guid> selectedCompanies, bool allowEmptyCompany,
        Guid? securityStamp, CancellationToken cancellationToken)
    {
        if (factory is null || securityStamp is null || !Guid.TryParse(userId, out var userKey) || userKey == Guid.Empty)
            return default;
        Guid? tenant;
        try
        {
            tenant = CheckTenant(tenantMode ? tenantId : null);
        }
        catch (SpoSecurityException)
        {
            return default;
        }

        var scope = tenant is { } t ? SpoTenantScope.ForTenant(t) : default;
        Guid stamp;
        FrozenSet<Guid> storeAllowed;
        await using (var space = factory.CreateSystemObjectSpace("security remote", scope))
        {
            var user = await SecurityRuntime.ReadLiveUserAsync(space, userKey, async: true, cancellationToken).ConfigureAwait(false);
            if (user is null || !user.Active || user.Locked == true)
                return default;
            // Fail closed: a token issued before a stamp rotation is no longer a session (same check as CreateContextAsync).
            if (!StampMatches(user.Stamp, securityStamp.Value))
                return default;
            stamp = user.Stamp;
            storeAllowed = await ReadAllowedCompaniesAsync(space, userKey, cancellationToken).ConfigureAwait(false);
        }

        FrozenSet<Guid> effectiveAllowed;
        if (!companyMode)
        {
            effectiveAllowed = FrozenSet<Guid>.Empty;
        }
        else
        {
            var mappedSet = allowedCompanies.ToHashSet();
            var cut = storeAllowed.Where(c => mappedSet.Contains(c)).ToHashSet();
            if (allowEmptyCompany && selectedCompanies.Count > 0)
                foreach (var c in selectedCompanies)
                    cut.Add(c);
            effectiveAllowed = cut.ToFrozenSet();
            if (!allowEmptyCompany)
                foreach (var c in selectedCompanies)
                    if (!effectiveAllowed.Contains(c))
                        return new(null, CompanyNotAllowed: true);
        }

        // Roles come from the user's stored assignments, never from the mapped role names (P1.F14.15 point 3).
        var handle = new SecurityContextHandle(realm, userKey.ToString("D"), userKey, stamp, tenant, effectiveAllowed, FrozenSet<string>.Empty);
        var context = new SpoSecurityContext(handle, null, FrozenSet<Guid>.Empty);
        try
        {
            if (companyMode && selectedCompanies.Count > 0)
            {
                context = context.WithCompany(selectedCompanies[0]);
                if (selectedCompanies.Count > 1)
                    context = context.WithActiveCompanies(selectedCompanies);
            }
            return new(context);
        }
        catch (SpoSecurityException ex) when (ex.Code == SpoSecurityException.CompanyNotAllowed)
        {
            return new(null, CompanyNotAllowed: true);
        }
        catch (SpoSecurityException)
        {
            return default;
        }
    }

    internal static bool StampMatches(Guid stored, Guid supplied)
    {
        Span<byte> a = stackalloc byte[16];
        Span<byte> b = stackalloc byte[16];
        stored.TryWriteBytes(a);
        supplied.TryWriteBytes(b);
        return CryptographicOperations.FixedTimeEquals(a, b);
    }
}
