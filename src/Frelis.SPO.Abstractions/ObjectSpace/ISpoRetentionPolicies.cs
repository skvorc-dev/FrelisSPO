using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Append-only retention policy management on a system ObjectSpace (D-94, card P1.F17.2).</summary>
/// <remarks>
/// Experimental (D-64). Every operation requires a system ObjectSpace scoped to a single tenant (<c>SPO1421</c>).
/// Policy rows are append-only: changes insert a new row with a later <c>validFrom</c> date; retiring a policy inserts
/// a row with <c>retention: null</c> that falls back to the attribute default.
/// </remarks>
public interface ISpoRetentionPolicies
{
    /// <summary>Appends a new retention policy row (or retires an earlier policy when <paramref name="retention"/> is <see langword="null"/>).</summary>
    /// <param name="companyId">Company identifier, or <see langword="null"/> for the tenant-wide default row.</param>
    /// <param name="purpose">Stable purpose identifier matching the attribute purpose grammar.</param>
    /// <param name="retention">The retention period, or <see langword="null"/> to retire the policy row and fall back to the attribute default.</param>
    /// <param name="legalBasis">Optional legal basis for this policy row.</param>
    /// <param name="lawReference">Optional statutory citation (at most 500 characters; control characters are stripped).</param>
    /// <param name="validFrom">Date from which the row takes effect; a past date requires <paramref name="backdate"/>.</param>
    /// <param name="reason">Mandatory reason recorded on the policy row and in the audit log.</param>
    /// <param name="backdate">Mandatory audit reason when <paramref name="validFrom"/> is earlier than today (UTC); otherwise <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The appended policy row.</returns>
    Task<SpoRetentionPolicy> SetAsync(
        Guid? companyId,
        string purpose,
        SpoRetentionPeriod? retention,
        SpoLegalBasis? legalBasis,
        string? lawReference,
        DateOnly validFrom,
        string reason,
        string? backdate = null,
        CancellationToken cancellationToken = default);

    /// <summary>Synchronous twin of <see cref="SetAsync"/>.</summary>
    /// <param name="companyId">The company identifier, or null for a tenant-wide policy.</param>
    /// <param name="purpose">The stable purpose identifier.</param>
    /// <param name="retention">The retention period, or null to retire the policy.</param>
    /// <param name="legalBasis">The optional legal basis.</param>
    /// <param name="lawReference">The optional statutory citation.</param>
    /// <param name="validFrom">The date on which the rule takes effect.</param>
    /// <param name="reason">The mandatory reason recorded with the change.</param>
    /// <param name="backdate">The audit reason required when the effective date is in the past.</param>
    SpoRetentionPolicy Set(
        Guid? companyId,
        string purpose,
        SpoRetentionPeriod? retention,
        SpoLegalBasis? legalBasis,
        string? lawReference,
        DateOnly validFrom,
        string reason,
        string? backdate = null);

    /// <summary>Resolves the effective retention rule for <paramref name="purpose"/> on <paramref name="date"/>: company row &gt; tenant default row &gt; attribute default.</summary>
    /// <param name="companyId">The company identifier, or null for the tenant-wide policy.</param>
    /// <param name="purpose">The purpose identifier.</param>
    /// <param name="date">The date for which to resolve the rule.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<SpoEffectiveRetention> GetEffectiveAsync(
        Guid? companyId,
        string purpose,
        DateOnly date,
        CancellationToken cancellationToken = default);

    /// <summary>Synchronous twin of <see cref="GetEffectiveAsync"/>.</summary>
    /// <param name="companyId">The company identifier, or null for the tenant-wide policy.</param>
    /// <param name="purpose">The purpose identifier.</param>
    /// <param name="date">The date for which to resolve the rule.</param>
    SpoEffectiveRetention GetEffective(Guid? companyId, string purpose, DateOnly date);

    /// <summary>Lists all append-only retention policy rows for the current tenant, ordered by purpose, company, and <c>ValidFrom</c>.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<SpoRetentionPolicy>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Synchronous twin of <see cref="ListAsync"/>.</summary>
    IReadOnlyList<SpoRetentionPolicy> List();

    /// <summary>Checks retention policy completeness and consistency against the model and database.</summary>
    /// <param name="cancellationToken">Cancels the consistency check.</param>
    Task<SpoPolicyCheckReport> CheckAsync(CancellationToken cancellationToken = default);

    /// <summary>Synchronous twin of <see cref="CheckAsync"/>.</summary>
    SpoPolicyCheckReport Check();
}
