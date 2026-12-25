using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Security;

/// <summary>
/// The field access of the security package (card P1.F14.6, D-88, D-89, D-149): a protected field (declared as a protected field, or confidential) that the
/// context's permission sets do not grant is "not granted" for reads and writes; every other field comes with its class, whose rows are the query filter's job.
/// Registered by <c>UseSecurity</c>; a system ObjectSpace never asks it.
/// </summary>
/// <remarks>
/// <para>Which sets decide: without company mode the one set; for a class that is not company-owned the set of the context's current company; for a company-owned
/// class every active company whose set grants <see cref="SpoOperations.Read"/> on the class, and a protected field is granted only when <b>every</b> one of them
/// grants it (fail closed). Companies that cannot read the class do not count; when none can, a protected field is not granted.</para>
/// <para>A read asks for <see cref="SpoOperations.Read"/> of the field, an update for <see cref="SpoOperations.Write"/>. The key, the version and the system fields
/// are always granted: the ORM needs them (SPO1170), and a protected-field row that names one cannot take them away.</para>
/// <para>Fail closed: without knowledge of the context's permissions (no security service, or an ObjectSpace never refreshed) a field the code protects is not
/// granted; the query filter then reads no row either. The public member of <see cref="ISpoFieldAccess"/>, which has no ObjectSpace, grants only the required
/// fields.</para>
/// </remarks>
internal sealed class SecurityFieldAccess(SecurityRealm realm) : ISpoSpaceFieldAccess
{
    private static readonly Guid UserId = SpoUser.SpoMetadata.Id.Value;
    private static readonly int PasswordHashFieldNumber = SpoUser.SpoMetadata.Properties.Single(p => p.ClrName == nameof(SpoUser.PasswordHash)).Number;
    private static readonly int MustChangePasswordFieldNumber = SpoUser.SpoMetadata.Properties.Single(p => p.ClrName == nameof(SpoUser.MustChangePassword)).Number;
    private static readonly int SecurityStampFieldNumber = SpoUser.SpoMetadata.Properties.Single(p => p.ClrName == nameof(SpoUser.SecurityStamp)).Number;
    private static readonly int IsLockedFieldNumber = SpoUser.SpoMetadata.Properties.Single(p => p.ClrName == nameof(SpoUser.IsLocked)).Number;

    /// <inheritdoc />
    public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(field);
        return Required(field) ? SpoFieldGrant.Granted : SpoFieldGrant.Denied;
    }

    /// <inheritdoc />
    public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context, ISpoObjectSpace space)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(space);
        if (context.IsSystem || Required(field))
            return SpoFieldGrant.Granted;
        if (type.Id == SpoSecurityChallenge.SpoMetadata.Id
            && field.ClrName is nameof(SpoSecurityChallenge.TokenHash) or nameof(SpoSecurityChallenge.SecurityStamp) or nameof(SpoSecurityChallenge.PasskeyOptionsJson) or nameof(SpoSecurityChallenge.SourceBucketHash))
            return SpoFieldGrant.Denied;
        if (type.Id == SpoPasskey.SpoMetadata.Id
            && field.ClrName is nameof(SpoPasskey.CredentialDigest) or nameof(SpoPasskey.CredentialId) or nameof(SpoPasskey.PublicKey))
            return SpoFieldGrant.Denied;
        if (type.Id == SpoLoginState.SpoMetadata.Id
            && field.ClrName is nameof(SpoLoginState.KeyId) or nameof(SpoLoginState.EncryptedSecret) or nameof(SpoLoginState.EnrollmentStamp))
            return SpoFieldGrant.Denied;
        if (type.Id == SpoRecoveryCode.SpoMetadata.Id
            && field.ClrName is nameof(SpoRecoveryCode.KeyId) or nameof(SpoRecoveryCode.Digest))
            return SpoFieldGrant.Denied;
        // Card P1.F14.24: SpoUser.SecurityStamp is an internal revocation token and is always withheld from non-system reads.
        if (type.Id.Value == SpoUserLogin.SpoMetadata.Id.Value && operation == SpoOperation.Read
            && field.ClrName is nameof(SpoUserLogin.Provider) or nameof(SpoUserLogin.SubjectId) or nameof(SpoUserLogin.IdentityKey))
            return SpoFieldGrant.Denied;
        if ((field.Number == PasswordHashFieldNumber || field.Number == MustChangePasswordFieldNumber || field.Number == SecurityStampFieldNumber || field.Number == IsLockedFieldNumber)
            && IsUserType(type))
        {
            if (operation == SpoOperation.Read && (field.Number == SecurityStampFieldNumber || field.Number == PasswordHashFieldNumber))
                return SpoFieldGrant.Denied;
            // The final local gate permits only the exact credential and flag staged by the user service for this user.
            if (operation != SpoOperation.Read && (field.Number == PasswordHashFieldNumber || field.Number == MustChangePasswordFieldNumber || field.Number == IsLockedFieldNumber))
                return space is SpoObjectSpace { IsRemote: false } ? SpoFieldGrant.Granted : SpoFieldGrant.Denied;
        }
        var access = operation == SpoOperation.Read ? SpoOperations.Read : SpoOperations.Write;
        var id = type.Id.Value;
        if (realm.Runtime is not { } runtime || runtime.KnowledgeOf(space) is not { } knowledge)
            return ProtectedInCode(type, field) || RuleModel.IsConfidential(id, field.Number) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;

        List<EffectivePermissions> deciding = [];
        if (!runtime.CompanyMode || !type.CompanyOwned)
        {
            if (knowledge.For(runtime.CompanyMode ? context.CurrentCompanyId : null) is { } set)
                deciding.Add(set);
        }
        else
        {
            foreach (var company in context.ActiveCompanyIds)
                if (knowledge.For(company) is { } set && set.Allows(id, SpoOperations.Read))
                    deciding.Add(set);
        }
        if (deciding.Count == 0)
            // Nothing can read the class: only whether the field is protected is left to decide (it is the same in every set of the tenant).
            return knowledge.Sets.Values.Any(s => s.IsProtected(id, field.Number)) || ProtectedInCode(type, field) || RuleModel.IsConfidential(id, field.Number)
                ? SpoFieldGrant.Denied
                : SpoFieldGrant.Granted;
        foreach (var set in deciding)
            if (!set.FieldAllowed(id, field.Number, access))
                return SpoFieldGrant.Denied;
        return SpoFieldGrant.Granted;
    }

    // The key (Id, D-110) and the system fields of the base classes (numbers above 1000000, the version among them) are what a save needs.
    private static bool Required(PropertyMetadata field) => BaseFieldNumbers.IsSystem(field.Number) || string.Equals(field.ClrName, "Id", StringComparison.Ordinal);

    private bool IsUserType(EntityMetadata type) =>
        type.Id.Value == UserId || type.Hierarchy?.RootId.Value == UserId
        || (realm.Runtime is { } runtime && runtime.Model.AncestorsOrSelf(type.Id.Value).Contains(UserId));

    private bool ProtectedInCode(EntityMetadata type, PropertyMetadata field)
    {
        if (realm.Runtime is { } runtime)
            return runtime.Model.IsCodeProtected(type.Id.Value, field.Number);
        if (realm.CodeProtectedFields.Count == 0)
            return false;
        var clrType = type.CreateInstance?.Invoke().GetType();
        foreach (var code in realm.CodeProtectedFields)
            if (string.Equals(code.FieldName, field.ClrName, StringComparison.Ordinal)
                && (string.Equals(code.EntityType.FullName?.Replace('+', '.'), type.ClrName, StringComparison.Ordinal)
                    || (clrType is not null && code.EntityType.IsAssignableFrom(clrType))))
                return true;
        return false;
    }
}
