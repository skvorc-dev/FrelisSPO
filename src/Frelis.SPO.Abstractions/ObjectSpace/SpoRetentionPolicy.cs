using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Where an effective retention rule came from (D-94, card P1.F17.2).</summary>
/// <remarks>Experimental (D-64).</remarks>
public enum SpoRetentionPolicySource
{
    /// <summary>No policy row and no attribute default apply.</summary>
    None = 0,

    /// <summary>The default retention declared on the <c>[SpoGdpr]</c> or <c>[SpoPrivacy]</c> attribute.</summary>
    AttributeDefault = 1,

    /// <summary>The tenant-wide default row (<c>company_id = Guid.Empty</c>) in <c>spo_retention_policy</c>.</summary>
    TenantDefault = 2,

    /// <summary>A company-specific row in <c>spo_retention_policy</c>.</summary>
    Company = 3,
}

/// <summary>One append-only row in <c>spo_retention_policy</c> (D-94, card P1.F17.2).</summary>
/// <param name="Id">Unique row identifier.</param>
/// <param name="CompanyId">The company this row applies to, or <see langword="null"/> for the tenant-wide default row.</param>
/// <param name="Purpose">The stable purpose identifier.</param>
/// <param name="Retention">The retention period, or <see langword="null"/> when this row retires an earlier policy and falls back to the attribute default.</param>
/// <param name="LegalBasis">The declared legal basis, or <see langword="null"/>.</param>
/// <param name="LawReference">Optional statutory or legal citation (at most 500 characters, control characters stripped).</param>
/// <param name="ValidFrom">The date from which this policy row takes effect.</param>
/// <param name="CreatedAtUtc">UTC timestamp when the row was appended.</param>
/// <param name="CreatedBy">Actor identifier that appended the row, or <see langword="null"/>.</param>
/// <param name="Reason">Mandatory reason recorded for appending the row.</param>
/// <param name="BackdateReason">Mandatory audit reason when <paramref name="ValidFrom"/> was in the past, or <see langword="null"/>.</param>
/// <remarks>Experimental (D-64).</remarks>
public sealed record SpoRetentionPolicy(
    Guid Id,
    Guid? CompanyId,
    string Purpose,
    SpoRetentionPeriod? Retention,
    SpoLegalBasis? LegalBasis,
    string? LawReference,
    DateOnly ValidFrom,
    DateTime CreatedAtUtc,
    string? CreatedBy,
    string Reason,
    string? BackdateReason);

/// <summary>The effective retention rule for a company, purpose, and date (D-94, card P1.F17.2).</summary>
/// <param name="Purpose">The queried purpose identifier.</param>
/// <param name="Retention">The effective retention period, or <see langword="null"/> if none is configured.</param>
/// <param name="LegalBasis">The effective legal basis, or <see langword="null"/>.</param>
/// <param name="LawReference">The statutory reference from the winning policy row, or <see langword="null"/>.</param>
/// <param name="Source">Whether the rule came from a company row, tenant default row, attribute default, or none.</param>
/// <param name="PolicyRow">The winning policy row when <paramref name="Source"/> is <see cref="SpoRetentionPolicySource.Company"/> or <see cref="SpoRetentionPolicySource.TenantDefault"/>; otherwise <see langword="null"/>.</param>
/// <remarks>Experimental (D-64).</remarks>
public sealed record SpoEffectiveRetention(
    string Purpose,
    SpoRetentionPeriod? Retention,
    SpoLegalBasis? LegalBasis,
    string? LawReference,
    SpoRetentionPolicySource Source,
    SpoRetentionPolicy? PolicyRow);
