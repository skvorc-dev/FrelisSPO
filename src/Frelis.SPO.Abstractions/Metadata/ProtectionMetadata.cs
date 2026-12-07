using System.Collections.ObjectModel;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Immutable description of how a property is protected: what <see cref="SpoGdprAttribute"/> or <see cref="SpoPrivacyAttribute"/> declares (D-93).</summary>
/// <remarks>
/// Produced by the source generator as <see cref="PropertyMetadata.Protection"/>. It describes the declaration only; the read and write path
/// (card P1.F16.4) acts on it. Experimental (D-64).
/// </remarks>
public sealed class ProtectionMetadata
{
    private const int MaxPathLength = 3;

    /// <summary>Creates the description; the path is copied.</summary>
    /// <param name="isPersonalData">True for personal data (<see cref="SpoGdprAttribute"/>), false for confidential data (<see cref="SpoPrivacyAttribute"/>).</param>
    /// <param name="retain">Whether the value stays readable when the person is erased; personal data only.</param>
    /// <param name="searchable">Whether the field can be searched for an exact value.</param>
    /// <param name="normalize">How the text of a searchable field is normalized.</param>
    /// <param name="subjectVia">The declared reference that leads to the data subject, or null; personal data only.</param>
    /// <param name="subjectPath">The field numbers of the references from the class to the data subject, or null; personal data only.</param>
    /// <param name="purpose">What the value is processed for (the grammar of <see cref="SpoGdprAttribute.Purpose"/>), or null.</param>
    /// <param name="retention">The default retention as text (the grammar of <see cref="SpoRetentionPeriod"/>), or null; needs a purpose.</param>
    /// <param name="retentionFrom">The name of the date field the retention counts from, or null for the creation time; needs a purpose; personal data only.</param>
    /// <param name="retentionFromField">The field number the build resolved <paramref name="retentionFrom"/> to, or null when the build did not; needs the name.</param>
    /// <param name="legalBasis">The legal basis; personal data only.</param>
    /// <param name="exportExclude">Whether the field is left out of the export of its person; personal data only.</param>
    /// <exception cref="ArgumentException">Confidential data has a setting of personal data (including a retention source, a legal basis and an export exclusion), the path is longer than three references or holds a number that is not positive, the normalization or the legal basis is not defined, the purpose or the retention is not of its grammar, or a retention or a retention source comes without a purpose.</exception>
    public ProtectionMetadata(bool isPersonalData, bool retain = false, bool searchable = false, SpoNormalize normalize = SpoNormalize.None,
        string? subjectVia = null, IEnumerable<int>? subjectPath = null, string? purpose = null, string? retention = null, string? retentionFrom = null,
        int? retentionFromField = null, SpoLegalBasis legalBasis = SpoLegalBasis.Unspecified, bool exportExclude = false)
    {
        if (!Enum.IsDefined(normalize))
            throw new ArgumentException("The normalization is not defined.", nameof(normalize));
        var path = subjectPath?.ToArray();
        if (!Enum.IsDefined(legalBasis))
            throw new ArgumentException("The legal basis is not defined.", nameof(legalBasis));
        if (!isPersonalData && (retain || subjectVia is not null || path is not null))
            throw new ArgumentException("Confidential data has no data subject and nothing to retain.", nameof(isPersonalData));
        if (!isPersonalData && (retentionFrom is not null || retentionFromField is not null || legalBasis != SpoLegalBasis.Unspecified || exportExclude))
            throw new ArgumentException("Confidential data has no retention source, legal basis or export exclusion.", nameof(isPersonalData));
        if (purpose is not null && !SpoPurposeRules.IsValid(purpose))
            throw new ArgumentException("The purpose is letters, digits and single dots, at most 64 characters.", nameof(purpose));
        SpoRetentionPeriod? period = null;
        if (retention is not null && !SpoRetentionPeriod.TryParse(retention, out period))
            throw new ArgumentException("The retention is not of the form P<n>Y<n>M<n>D or P<n>W.", nameof(retention));
        if (purpose is null && (retention is not null || retentionFrom is not null))
            throw new ArgumentException("A retention and a retention source belong to a purpose.", nameof(purpose));
        if (retentionFrom is not null && string.IsNullOrWhiteSpace(retentionFrom))
            throw new ArgumentException("The retention source names a field.", nameof(retentionFrom));
        if (retentionFromField is not null && (retentionFrom is null || retentionFromField <= 0))
            throw new ArgumentException("The retention source number is positive and comes with its name.", nameof(retentionFromField));
        if (path is not null && (path.Length > MaxPathLength || Array.Exists(path, static number => number <= 0)))
            throw new ArgumentException("A subject path is at most three positive field numbers.", nameof(subjectPath));
        IsPersonalData = isPersonalData;
        Retain = retain;
        Searchable = searchable;
        Normalize = normalize;
        SubjectVia = subjectVia;
        SubjectPath = path is null ? null : new ReadOnlyCollection<int>(path);
        Purpose = purpose;
        Retention = period;
        RetentionFrom = retentionFrom;
        RetentionFromField = retentionFromField;
        LegalBasis = legalBasis;
        ExportExclude = exportExclude;
    }

    /// <summary>True for personal data (<see cref="SpoGdprAttribute"/>), false for confidential data (<see cref="SpoPrivacyAttribute"/>).</summary>
    public bool IsPersonalData { get; }

    /// <summary>Whether the value stays readable when the person is erased.</summary>
    public bool Retain { get; }

    /// <summary>Whether the field can be searched for an exact value.</summary>
    public bool Searchable { get; }

    /// <summary>How the text of a searchable field is normalized.</summary>
    public SpoNormalize Normalize { get; }

    /// <summary>The reference that <see cref="SpoGdprAttribute.SubjectVia"/> names, or null.</summary>
    public string? SubjectVia { get; }

    /// <summary>
    /// The path to the data subject as the build resolved it: the field number of a reference of this class, then of a reference of
    /// its target, and so on. Empty when the object is its own data subject.
    /// </summary>
    /// <remarks>
    /// Null for confidential data, and for personal data whose path the build could not resolve: a path that needs a class of
    /// another assembly, and a field of an abstract class that only a derived class leads to a subject. Activation resolves every
    /// path against the whole model and is the authority; a path it cannot resolve is an error (SPO1312).
    /// </remarks>
    public IReadOnlyList<int>? SubjectPath { get; }

    /// <summary>What the value is processed for, or null (D-94): the key of the retention policy rows.</summary>
    public string? Purpose { get; }

    /// <summary>The default retention that applies when no policy row does, or null.</summary>
    public SpoRetentionPeriod? Retention { get; }

    /// <summary>The name of the date field the retention counts from, or null for the creation time of the row.</summary>
    public string? RetentionFrom { get; }

    /// <summary>The field number of <see cref="RetentionFrom"/> as the build resolved it, or null when it is not set or the build could not tell; activation checks it.</summary>
    public int? RetentionFromField { get; }

    /// <summary>The legal basis of the processing; <see cref="SpoLegalBasis.Unspecified"/> when none is stated.</summary>
    public SpoLegalBasis LegalBasis { get; }

    /// <summary>Whether the field is left out of the export of its person.</summary>
    public bool ExportExclude { get; }
}
