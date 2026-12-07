using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Core.Audit;

/// <summary>
/// Resolves effective per-entity audit levels and per-property audit treatments from declarations and model defaults (D-92, card P1.F15.1).
/// </summary>
internal static class AuditResolution
{
    /// <summary>
    /// Effective level of <paramref name="entity"/>: class override wins over model default, never below <see cref="SpoAuditLevel.Basic"/>.
    /// Non-persistent classes always resolve to <see cref="SpoAuditLevel.Basic"/> (never audited).
    /// </summary>
    internal static SpoAuditLevel ResolveLevel(EntityMetadata entity, SpoAuditLevel modelLevel)
    {
        if (!entity.IsPersistent)
            return SpoAuditLevel.Basic;
        var level = entity.AuditLevel ?? modelLevel;
        return level < SpoAuditLevel.Basic ? SpoAuditLevel.Basic : level;
    }

    /// <summary>
    /// Effective treatment of <paramref name="property"/> by the precedence rule:
    /// <see cref="SpoAuditTreatment.Exclude"/> &gt; personal/confidential (<see cref="SpoAuditTreatment.SizeOnly"/> if big, else
    /// <see cref="SpoAuditTreatment.Personal"/>/<see cref="SpoAuditTreatment.Confidential"/>) &gt; <see cref="SpoAuditTreatment.Mask"/>
    /// &gt; <see cref="SpoAuditTreatment.Hash"/> (if big) &gt; <see cref="SpoAuditTreatment.Plain"/>.
    /// </summary>
    internal static SpoAuditTreatment ResolveTreatment(PropertyMetadata property)
    {
        var isBig = IsBigValue(property);
        if (property.AuditTreatment == SpoAuditTreatment.Exclude)
            return SpoAuditTreatment.Exclude;
        if (property.Protection is { } protection)
        {
            if (isBig)
                return SpoAuditTreatment.SizeOnly;
            return protection.IsPersonalData ? SpoAuditTreatment.Personal : SpoAuditTreatment.Confidential;
        }
        if (property.AuditTreatment == SpoAuditTreatment.Mask)
            return SpoAuditTreatment.Mask;
        return isBig ? SpoAuditTreatment.Hash : SpoAuditTreatment.Plain;
    }

    internal static bool IsBigValue(PropertyMetadata property) => property.ClrType == typeof(byte[]);
}
