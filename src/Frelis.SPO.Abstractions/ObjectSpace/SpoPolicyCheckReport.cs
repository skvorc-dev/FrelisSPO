namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>A company-specific retention policy row whose purpose is only used on non-company-owned entities (D-94, card P1.F17.2).</summary>
/// <param name="CompanyId">The company identifier on the unused policy row.</param>
/// <param name="Purpose">The purpose identifier.</param>
/// <remarks>Experimental (D-64).</remarks>
public sealed record SpoUnusedCompanyPolicy(Guid CompanyId, string Purpose);

/// <summary>A protected field whose <c>RetentionFrom</c> column contains <see langword="null"/> values in stored rows (D-94, card P1.F17.2).</summary>
/// <param name="Entity">The entity CLR name.</param>
/// <param name="Field">The protected property name.</param>
/// <param name="RetentionFromField">The <c>RetentionFrom</c> date property name.</param>
/// <param name="NullRowCount">Number of rows in the tenant whose <c>RetentionFrom</c> column is <see langword="null"/>.</param>
/// <remarks>Experimental (D-64).</remarks>
public sealed record SpoNullRetentionFromFinding(string Entity, string Field, string RetentionFromField, long NullRowCount);

/// <summary>Diagnostic report returned by <see cref="ISpoRetentionPolicies.CheckAsync"/> and <see cref="ISpoRetentionPolicies.Check"/> (D-94, card P1.F17.2).</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SpoPolicyCheckReport
{
    /// <summary>Creates a policy check report.</summary>
    /// <param name="purposesWithoutPolicies">Declared purposes without active policies.</param>
    /// <param name="unusedPolicyPurposes">Policy purposes that no protected field declares.</param>
    /// <param name="companyPoliciesForSharedPurposes">Company policies for purposes used only by shared entities.</param>
    /// <param name="nullRetentionFromRows">Protected fields with missing retention start dates in stored rows.</param>
    /// <exception cref="ArgumentNullException">One or more finding lists are null.</exception>
    public SpoPolicyCheckReport(
        IReadOnlyList<string> purposesWithoutPolicies,
        IReadOnlyList<string> unusedPolicyPurposes,
        IReadOnlyList<SpoUnusedCompanyPolicy> companyPoliciesForSharedPurposes,
        IReadOnlyList<SpoNullRetentionFromFinding> nullRetentionFromRows)
    {
        ArgumentNullException.ThrowIfNull(purposesWithoutPolicies);
        ArgumentNullException.ThrowIfNull(unusedPolicyPurposes);
        ArgumentNullException.ThrowIfNull(companyPoliciesForSharedPurposes);
        ArgumentNullException.ThrowIfNull(nullRetentionFromRows);
        PurposesWithoutPolicies = Array.AsReadOnly(purposesWithoutPolicies.ToArray());
        UnusedPolicyPurposes = Array.AsReadOnly(unusedPolicyPurposes.ToArray());
        CompanyPoliciesForSharedPurposes = Array.AsReadOnly(companyPoliciesForSharedPurposes.ToArray());
        NullRetentionFromRows = Array.AsReadOnly(nullRetentionFromRows.ToArray());
    }

    /// <summary>Purposes declared in the model that have no active policy row in <c>spo_retention_policy</c>.</summary>
    public IReadOnlyList<string> PurposesWithoutPolicies { get; }

    /// <summary>Purposes present in <c>spo_retention_policy</c> that no protected field in the model declares.</summary>
    public IReadOnlyList<string> UnusedPolicyPurposes { get; }

    /// <summary>Company-specific policy rows whose purpose is only used on entities that are not company-owned.</summary>
    public IReadOnlyList<SpoUnusedCompanyPolicy> CompanyPoliciesForSharedPurposes { get; }

    /// <summary>Protected fields whose <c>RetentionFrom</c> column is <see langword="null"/> on one or more stored rows.</summary>
    public IReadOnlyList<SpoNullRetentionFromFinding> NullRetentionFromRows { get; }

    /// <summary>Whether any check finding was reported.</summary>
    public bool HasFindings =>
        PurposesWithoutPolicies.Count > 0
        || UnusedPolicyPurposes.Count > 0
        || CompanyPoliciesForSharedPurposes.Count > 0
        || NullRetentionFromRows.Count > 0;
}
