using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>
/// One row whose personal-data fields for a purpose have passed their effective retention period (D-94, card P1.F17.5).
/// </summary>
/// <remarks>Experimental (D-64).</remarks>
/// <param name="Entity">CLR name of the entity holding the expired fields.</param>
/// <param name="Key">Primary key of the row.</param>
/// <param name="RowVersion">Stored row version at search time (re-checked in <c>WHERE</c> by <c>EraseExpiredAsync</c>), or null when unversioned.</param>
/// <param name="CompanyId">Owning company id for company-owned entities, or null for shared entities.</param>
/// <param name="Fields">CLR names of the non-null personal fields of <paramref name="Purpose"/> on this row.</param>
/// <param name="Purpose">The retention purpose.</param>
/// <param name="EffectivePeriod">The effective retention period that determined expiry.</param>
/// <param name="PolicySource">Where <paramref name="EffectivePeriod"/> came from (company policy, tenant default, or attribute default).</param>
/// <param name="ExpiredSince">The UTC date on which the row's retention period ended.</param>
/// <param name="IsRestricted">True when the data subject is currently under processing restriction (skipped by <c>EraseExpiredAsync</c> unless overridden).</param>
/// <param name="SubjectEntity">CLR name of the data-subject root entity, when resolved.</param>
/// <param name="SubjectKey">Canonical key text of the data subject, when resolved.</param>
public sealed record SpoExpiredItem(
    string Entity,
    SpoKeyValue Key,
    long? RowVersion,
    Guid? CompanyId,
    IReadOnlyList<string> Fields,
    string Purpose,
    SpoRetentionPeriod EffectivePeriod,
    SpoRetentionPolicySource PolicySource,
    DateOnly ExpiredSince,
    bool IsRestricted,
    string? SubjectEntity = null,
    string? SubjectKey = null);
