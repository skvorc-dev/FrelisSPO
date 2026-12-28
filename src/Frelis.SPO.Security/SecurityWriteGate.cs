using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Security.Passwords;

namespace Frelis.SPO.Security;

/// <summary>
/// The security package's write gate (card P1.F14.7, D-88, D-89, D-149): checks every insert, update, delete, restore and purge
/// against the compiled permission set of the row's company, on old and new values, and attaches a structured
/// <see cref="Abstractions.Exceptions.SpoDenialExplanation"/> to every denial.
/// </summary>
internal sealed class SecurityWriteGate(SecurityRealm realm) : ISpoSpaceWriteGate, ISpoSpaceBulkWriteGate
{
    /// <inheritdoc />
    public bool CheckSystemWrites => true;

    /// <inheritdoc />
    /// <remarks>Without an ObjectSpace there is no compiled permission knowledge: fail closed.</remarks>
    public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsSystem)
            return SpoGateResult.Allow;
        return Deny(change.Operation, change.Type, change.Object, null, context.CurrentCompanyId, null, context, DenialExplanation.NoPermissions);
    }

    // The hooks of these classes raise the security version of the tenant or give the user a new stamp, which is how every other process and
    // every open ObjectSpace learns of a change. A bulk statement runs no hook, so it is refused for a system ObjectSpace too. The rows the
    // package itself writes in bulk (sign-in attempts, continuations, recovery codes) carry no right. Of a user, only fields that decide
    // neither access nor the sign-in name may be set.
    private static bool SkipsSecurityHooks(SpoBulkChange change)
    {
        var type = change.Type;
        if (!SecurityQueryFilter.IsSecurityClass(type) && type.Hierarchy?.RootId != SpoUser.SpoMetadata.Id)
            return false;
        if (type.Id == SpoUserState.SpoMetadata.Id || type.Id == SpoSecurityChallenge.SpoMetadata.Id
            || type.Id == SpoLoginState.SpoMetadata.Id || type.Id == SpoRecoveryCode.SpoMetadata.Id)
            return false;
        var isUser = type.Id == SpoUser.SpoMetadata.Id || type.Hierarchy?.RootId == SpoUser.SpoMetadata.Id;
        return !isUser || change.Operation != SpoWriteOperation.Update
            || change.SetFields.Any(static name => name is nameof(SpoUser.PasswordHash) or nameof(SpoUser.MustChangePassword) or nameof(SpoUser.SecurityStamp)
                or nameof(SpoUser.IsLocked) or nameof(SpoUser.IsActive) or nameof(SpoUser.UserName) or nameof(SpoUser.NormalizedUserName));
    }

    /// <inheritdoc />
    /// <remarks>Without an ObjectSpace there is no compiled permission knowledge: a purge, which needs the purge grant, is refused.</remarks>
    public SpoBulkGateResult CheckBulk(SpoBulkChange change, ISpoExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsSystem)
            return SkipsSecurityHooks(change) ? SpoBulkGateResult.Deny(DenialExplanation.HookBypassed) : SpoBulkGateResult.Allow;
        if (SecurityQueryFilter.IsSecurityClass(change.Type) || change.Operation == SpoWriteOperation.Purge)
            return SpoBulkGateResult.Deny(SecurityQueryFilter.IsSecurityClass(change.Type) ? DenialExplanation.HookBypassed : DenialExplanation.NoPermissions);
        return SpoBulkGateResult.Allow;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Rights, credentials and user access change through objects even for system ObjectSpaces. Security classes cannot be changed in bulk by a non-system ObjectSpace. For ordinary classes,
    /// <see cref="SecurityQueryFilter"/> and <see cref="SecurityFieldAccess"/> enforce the per-company write, delete and purge grants
    /// and the protected-field grants in SQL on the bulk statement. The gate refuses a class on which no active company grants the operation.
    /// </remarks>
    public SpoBulkGateResult CheckBulk(SpoBulkChange change, ISpoExecutionContext context, ISpoObjectSpace space)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(space);
        if (context.IsSystem)
            return SkipsSecurityHooks(change) ? SpoBulkGateResult.Deny(DenialExplanation.HookBypassed) : SpoBulkGateResult.Allow;
        if (SecurityQueryFilter.IsSecurityClass(change.Type))
            return SpoBulkGateResult.Deny(DenialExplanation.HookBypassed);
        if (MapOperation(change.Operation) is not { } grant)
            return SpoBulkGateResult.Deny(DenialExplanation.TypeNotGranted);
        var rows = SecurityQueryFilter.RowsGranted(realm, change.Type, grant, context, space);
        if (SpoFilter.False.Equals(rows))
            return SpoBulkGateResult.Deny(DenialExplanation.TypeNotGranted);
        return SpoBulkGateResult.Allow;
    }

    private static SpoGateResult CheckAccountLockWrite(SpoChangeEntry change, ISpoExecutionContext context, ISpoObjectSpace space, SpoUser user)
    {
        if (change.Operation is not (SpoWriteOperation.Insert or SpoWriteOperation.Update) || !change.IsChanged(nameof(SpoUser.IsLocked)))
            return SpoGateResult.Allow;
        if (!context.IsSystem && !SecurityVersions.IsPreparedLock(user))
            return SpoGateResult.Deny(SpoSecurityException.SecurityDataDenied);
        var rotated = change.Operation == SpoWriteOperation.Insert ? user.SecurityStamp != Guid.Empty : SecurityVersions.HasRotatedStamp(space, user);
        return rotated ? SpoGateResult.Allow : SpoGateResult.Deny(SpoSecurityException.SecurityDataDenied);
    }

    private async ValueTask<SpoGateResult> CheckCredentialWriteAsync(SpoChangeEntry change, ISpoExecutionContext context,
        ISpoObjectSpace space, SpoUser user, bool async, CancellationToken cancellationToken)
    {
        if (change.Operation is not (SpoWriteOperation.Insert or SpoWriteOperation.Update)
            || !(change.IsChanged(nameof(SpoUser.PasswordHash)) || change.IsChanged(nameof(SpoUser.MustChangePassword))))
            return SpoGateResult.Allow;
        if (!context.IsSystem && !PrimaryFactors.IsPrepared(space, user))
            return SpoGateResult.Deny(SpoSecurityException.SecurityDataDenied);
        var writesHash = change.Operation == SpoWriteOperation.Insert || change.IsChanged(nameof(SpoUser.PasswordHash));
        if (!PasswordSettings.IsCredentialSupported(realm, user.PasswordHash, writesHash))
            return SpoGateResult.Deny(SpoSecurityException.PasswordHashInvalid);
        if (change.Operation == SpoWriteOperation.Insert)
            return user.SecurityStamp != Guid.Empty ? SpoGateResult.Allow : SpoGateResult.Deny(SpoSecurityException.PasswordHashInvalid);
        // Only a package-prepared, exact system rehash may keep its stamp. Other access changes still require rotation.
        if (PrimaryFactors.PreservesRehashStamp(space, user)
            && !change.IsChanged(nameof(SpoUser.MustChangePassword)) && !change.IsChanged(nameof(SpoUser.SecurityStamp))
            && !change.IsChanged(nameof(SpoUser.IsActive)) && !change.IsChanged(nameof(SpoUser.IsLocked)))
            return SpoGateResult.Allow;
        // The authorized final credential may have been assigned by the derived server hook after its base call.
        if (!SecurityVersions.HasRotatedStamp(space, user) && context.IsSystem
            && (!writesHash || (user.PasswordHash is not null && realm.PasswordLoginMode != SpoPasswordLogin.Disabled
                && (realm.PasswordLoginMode != SpoPasswordLogin.DisabledWhenExternalLinked
                    || !await PrimaryFactors.HasExternalAsync(space, user, async, cancellationToken).ConfigureAwait(false)))))
            SecurityVersions.TouchUser(space, user);
        if (!SecurityVersions.HasRotatedStamp(space, user))
            return SpoGateResult.Deny(SpoSecurityException.PasswordHashInvalid);
        if (!PrimaryFactors.IsPreparedRehash(space, user) && user.PasswordHash is not null)
            space.Audit.StageSecurityEvent(SpoAuditKind.PasswordChanged, user);
        return SpoGateResult.Allow;
    }

    /// <inheritdoc />
    public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context, ISpoObjectSpace space, Guid? companyId, Guid? originalCompanyId) =>
        CheckCoreAsync(change, context, space, companyId, originalCompanyId, async: false, default).GetAwaiter().GetResult();

    /// <inheritdoc />
    public ValueTask<SpoGateResult> CheckAsync(SpoChangeEntry change, ISpoExecutionContext context, ISpoObjectSpace space, Guid? companyId,
        Guid? originalCompanyId, CancellationToken cancellationToken) =>
        CheckCoreAsync(change, context, space, companyId, originalCompanyId, async: true, cancellationToken);

    private async ValueTask<SpoGateResult> CheckCoreAsync(SpoChangeEntry change, ISpoExecutionContext context, ISpoObjectSpace space,
        Guid? companyId, Guid? originalCompanyId, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(space);
        if (change.Object is SpoUser user)
        {
            var validation = await CheckCredentialWriteAsync(change, context, space, user, async, cancellationToken).ConfigureAwait(false);
            if (validation.IsAllowed)
                validation = CheckAccountLockWrite(change, context, space, user);
            if (validation.IsAllowed && SecurityVersions.HasRotatedStamp(space, user))
                SecurityVersions.MarkValidatedStamp(space, user);
            SecurityVersions.ClearRotatedStamp(space, user);
            if (!validation.IsAllowed)
                return validation;
        }
        if (context.IsSystem)
            return SpoGateResult.Allow;

        // Security classes are governed by SecurityDataRules (SPO1306/SPO1307) in their hooks. If a derived user class overrode
        // OnSavingServer or OnDeleting without calling base, it was not verified and fails closed here (P1.F14.4 carry-over).
        if (SecurityQueryFilter.IsSecurityClass(change.Type))
        {
            if (SecurityDataRules.ConsumeVerified(space, change.Object))
                return SpoGateResult.Allow;
            return Deny(change.Operation, change.Type, change.Object, null, companyId ?? context.CurrentCompanyId, null, context, DenialExplanation.HookBypassed);
        }

        if (realm.Runtime is not { } runtime || runtime.KnowledgeOf(space) is not { } knowledge)
            return Deny(change.Operation, change.Type, change.Object, null, companyId ?? context.CurrentCompanyId, null, context, DenialExplanation.NoPermissions);

        if (MapOperation(change.Operation) is not { } requiredOp)
            return Deny(change.Operation, change.Type, change.Object, null, companyId ?? context.CurrentCompanyId, null, context, DenialExplanation.TypeNotGranted);

        var entityId = change.Type.Id.Value;
        Guid? origCompany;
        Guid? targetCompany;
        if (!runtime.CompanyMode || !change.Type.CompanyOwned)
        {
            targetCompany = runtime.CompanyMode ? context.CurrentCompanyId : null;
            origCompany = change.Operation == SpoWriteOperation.Insert ? null : targetCompany;
        }
        else if (change.Operation == SpoWriteOperation.Insert)
        {
            origCompany = null;
            targetCompany = companyId ?? context.CurrentCompanyId;
        }
        else
        {
            origCompany = originalCompanyId ?? companyId;
            targetCompany = companyId ?? originalCompanyId;
        }

        // 1. Old values against the original company's set (for Update, Delete, Restore, Purge).
        EffectivePermissions? origSet = null;
        if (change.Operation != SpoWriteOperation.Insert)
        {
            origSet = knowledge.For(origCompany);
            if (origSet is null)
                return Deny(change.Operation, change.Type, change.Object, null, origCompany, null, context, DenialExplanation.NoPermissions);
            if (!origSet.Allows(entityId, requiredOp))
                return Deny(change.Operation, change.Type, change.Object, null, origCompany, origSet, context, DenialExplanation.TypeNotGranted);
            if (!origSet.Administrative)
            {
                var filter = origSet.FilterFor(entityId, requiredOp);
                if (SpoFilter.False.Equals(filter))
                    return Deny(change.Operation, change.Type, change.Object, null, origCompany, origSet, context, DenialExplanation.TypeNotGranted);
                if (filter is not null && !MatchesOriginal(space, filter, change.Object, context, origCompany))
                    return Deny(change.Operation, change.Type, change.Object, null, origCompany, origSet, context, DenialExplanation.CriteriaNotMatched);
            }
        }

        // 2. New values against the target company's set (for Insert, Update, Restore).
        // Moving a row between companies needs Write on the old company AND Create on the new company.
        EffectivePermissions? newSet = null;
        if (change.Operation is SpoWriteOperation.Insert or SpoWriteOperation.Update or SpoWriteOperation.Restore)
        {
            newSet = knowledge.For(targetCompany);
            if (newSet is null)
                return Deny(change.Operation, change.Type, change.Object, null, targetCompany, null, context, DenialExplanation.NoPermissions);
            var newOp = change.Operation == SpoWriteOperation.Update && origCompany != targetCompany ? SpoOperations.Create : requiredOp;
            if (!newSet.Allows(entityId, newOp))
                return Deny(change.Operation, change.Type, change.Object, null, targetCompany, newSet, context, DenialExplanation.TypeNotGranted);
            if (!newSet.Administrative)
            {
                var filter = newSet.FilterFor(entityId, newOp);
                if (SpoFilter.False.Equals(filter))
                    return Deny(change.Operation, change.Type, change.Object, null, targetCompany, newSet, context, DenialExplanation.TypeNotGranted);
                if (filter is not null && !MatchesWritten(space, filter, change.Object, context, change.Operation == SpoWriteOperation.Insert, targetCompany))
                    return Deny(change.Operation, change.Type, change.Object, null, targetCompany, newSet, context, DenialExplanation.CriteriaNotMatched);
            }
        }

        // 3. Protected fields on changed properties (Insert, Update, Restore, soft Delete).
        if (change.Operation != SpoWriteOperation.Purge && (change.Operation != SpoWriteOperation.Delete || HasSoftDelete(space, change.Type)))
        {
            var fieldSet = newSet ?? origSet;
            var fieldCompany = newSet is not null ? targetCompany : origCompany;
            if (fieldSet is not null && !fieldSet.Administrative)
            {
                foreach (var propertyName in change.ChangedProperties)
                {
                    var prop = FindProperty(change.Type, propertyName);
                    if (prop is null || BaseFieldNumbers.IsSystem(prop.Number) || string.Equals(prop.ClrName, "Id", StringComparison.Ordinal))
                        continue;
                    if (!fieldSet.FieldAllowed(entityId, prop.Number, SpoOperations.Write))
                        return Deny(change.Operation, change.Type, change.Object, prop.ClrName, fieldCompany, fieldSet, context, DenialExplanation.FieldNotGranted);
                }
            }
        }

        return SpoGateResult.Allow;
    }

    internal static SpoOperations? MapOperation(SpoWriteOperation operation) => operation switch
    {
        SpoWriteOperation.Insert => SpoOperations.Create,
        SpoWriteOperation.Update => SpoOperations.Write,
        SpoWriteOperation.Delete => SpoOperations.Delete,
        SpoWriteOperation.Restore => SpoOperations.Restore,
        SpoWriteOperation.Purge => SpoOperations.Purge,
        _ => null,
    };

    private static bool MatchesOriginal(ISpoObjectSpace space, SpoFilter filter, SPOLiteObject entity, ISpoExecutionContext context, Guid? company)
    {
        if (space is not SpoObjectSpace local || local.Model.FindEntity(entity.GetType()) is not { } info)
            return false;
        if (FilterEvaluator.CollectionOf(filter) is { } collection)
            throw SpoQueryNotSupportedException.ForOperator(collection);
        var evaluator = FilterEvaluator.Create(filter, info, local.Model.FindEntity);
        return evaluator.Matches(entity, context, original: true, company: company);
    }

    private static bool MatchesWritten(ISpoObjectSpace space, SpoFilter filter, SPOLiteObject entity, ISpoExecutionContext context, bool insert, Guid? company)
    {
        if (space is not SpoObjectSpace local)
            return false;
        return local.EvaluateFilterAsWritten(filter, entity, insert, company);
    }

    private static bool HasSoftDelete(ISpoObjectSpace space, EntityMetadata type) =>
        space is not SpoObjectSpace local || local.Model.FindEntity(type.Id.Value)?.HasSoftDelete != false;

    // A changed member of a complex value is named "Property.Member"; the property is what is granted.
    private static PropertyMetadata? FindProperty(EntityMetadata type, string clrName)
    {
        if (clrName.IndexOf('.', StringComparison.Ordinal) is var dot and > 0)
            clrName = clrName[..dot];
        foreach (var prop in type.Properties)
            if (string.Equals(prop.ClrName, clrName, StringComparison.Ordinal))
                return prop;
        return null;
    }

    internal SpoGateResult CheckForCompanyMove(EntityMetadata type, SPOLiteObject entity, ISpoExecutionContext context, ISpoObjectSpace space,
        Guid? originalCompanyId, Guid? targetCompanyId)
    {
        var entry = new SpoChangeEntry(new SpoSavingContext(space, context, CancellationToken.None));
        entry.Reset(entity, type, SpoWriteOperation.Update, type.Properties, new int[type.Properties.Count]);
        try
        {
            return Check(entry, context, space, targetCompanyId, originalCompanyId);
        }
        finally
        {
            entry.Clear();
        }
    }

    private static SpoGateResult Deny(SpoWriteOperation operation, EntityMetadata type, SPOLiteObject entity, string? field, Guid? companyId,
        EffectivePermissions? permissions, ISpoExecutionContext context, string reasonCode) =>
        SpoGateResult.Deny(reasonCode, DenialExplanation.Create(operation, type, entity, field, companyId, permissions, context, reasonCode));
}
