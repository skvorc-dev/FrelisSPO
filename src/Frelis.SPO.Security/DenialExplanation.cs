using System.Globalization;
using System.Text;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Security;

/// <summary>
/// Builds <see cref="SpoDenialExplanation"/> instances for <see cref="SecurityWriteGate"/> (card P1.F14.7, D-89, D-149).
/// </summary>
/// <remarks>
/// Every explanation names metadata and role names only — operation, entity, key, deciding field, company, considered roles,
/// unknown external role names, and reason code — never any non-key property value of the object.
/// </remarks>
internal static class DenialExplanation
{
    internal const string TypeNotGranted = "spo.security.type-not-granted";
    internal const string CriteriaNotMatched = "spo.security.criteria-not-matched";
    internal const string FieldNotGranted = "spo.security.field-not-granted";
    internal const string NoPermissions = "spo.security.no-permissions";
    internal const string HookBypassed = "spo.security.hook-bypassed";

    internal static SpoDenialExplanation Create(
        SpoWriteOperation operation,
        EntityMetadata type,
        SPOLiteObject? entity,
        string? field,
        Guid? companyId,
        EffectivePermissions? permissions,
        ISpoExecutionContext context,
        string reasonCode)
    {
        var key = entity is null ? null : KeyOf(entity, type);
        IReadOnlyList<string> considered = permissions?.RoleNames ?? [];
        IReadOnlyList<string> unknown = permissions?.UnknownNames ?? UnknownFromContext(context, companyId);
        var summary = FormatSummary(operation, type.ClrName, key, field, companyId, considered, unknown, reasonCode);
        return new SpoDenialExplanation(operation, type.ClrName, key, field, companyId, considered, unknown, reasonCode, summary);
    }

    private static string? KeyOf(SPOLiteObject entity, EntityMetadata type)
    {
        foreach (var prop in type.Properties)
            if (string.Equals(prop.ClrName, "Id", StringComparison.Ordinal) && prop.GetValue is { } get)
                return Convert.ToString(get(entity), CultureInfo.InvariantCulture);
        return null;
    }

    private static IReadOnlyList<string> UnknownFromContext(ISpoExecutionContext context, Guid? companyId) =>
        context is SpoSecurityContext { Handle.Realm.IsExternal: true } sealedContext
            ? [.. sealedContext.Handle.ExternalRolesFor(companyId).Order(StringComparer.Ordinal)]
            : [];

    private static string FormatSummary(
        SpoWriteOperation operation,
        string entity,
        string? key,
        string? field,
        Guid? companyId,
        IReadOnlyList<string> considered,
        IReadOnlyList<string> unknown,
        string reasonCode)
    {
        var sb = new StringBuilder();
        sb.Append(operation).Append(' ').Append(entity);
        if (!string.IsNullOrEmpty(key))
            sb.Append(" [").Append(key).Append(']');
        if (!string.IsNullOrEmpty(field))
            sb.Append('.').Append(field);
        if (companyId is { } c)
            sb.Append(" (company ").Append(c.ToString("D", CultureInfo.InvariantCulture)).Append(')');
        sb.Append(" denied (").Append(reasonCode).Append("); roles: ");
        sb.Append(considered.Count == 0 ? "<none>" : string.Join(", ", considered));
        if (unknown.Count > 0)
            sb.Append("; unknown roles: ").Append(string.Join(", ", unknown));
        return sb.ToString();
    }
}
