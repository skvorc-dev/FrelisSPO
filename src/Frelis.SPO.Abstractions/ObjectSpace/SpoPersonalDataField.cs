using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>One protected field in the personal-data inventory of a model (D-94): what it is, what for, how long it is kept and how it is found again.</summary>
/// <remarks>Read-only description of the model. It states what the model declares; it does not say that the processing is lawful. Experimental (D-64).</remarks>
public sealed class SpoPersonalDataField
{
    /// <summary>Creates the description.</summary>
    /// <param name="entity">The class name of the entity.</param>
    /// <param name="entityId">The entity id.</param>
    /// <param name="field">The property name.</param>
    /// <param name="fieldNumber">The field number.</param>
    /// <param name="kind">Personal or confidential.</param>
    /// <param name="purpose">The purpose, or null.</param>
    /// <param name="legalBasis">The legal basis; <see cref="SpoLegalBasis.Unspecified"/> when none is stated.</param>
    /// <param name="defaultRetention">The default retention, or null.</param>
    /// <param name="retentionFrom">The name of the field the retention counts from (<c>CreatedAt</c> by default), or null when the field has no retention or purpose.</param>
    /// <param name="retained">Whether the value stays readable after the person is erased.</param>
    /// <param name="searchable">Whether the field can be searched for an exact value.</param>
    /// <param name="subjectPath">The names of the references from the entity to the data subject; empty when the entity is the subject or the field is confidential.</param>
    /// <param name="subjectRequired">Whether a save needs a data subject for the value; false for confidential data.</param>
    /// <param name="exportExcluded">Whether the field is left out of the export of its person.</param>
    public SpoPersonalDataField(string entity, EntityId entityId, string field, int fieldNumber, SpoPersonalDataKind kind, string? purpose,
        SpoLegalBasis legalBasis, SpoRetentionPeriod? defaultRetention, string? retentionFrom, bool retained, bool searchable,
        IEnumerable<string> subjectPath, bool subjectRequired, bool exportExcluded)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entity);
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        ArgumentNullException.ThrowIfNull(subjectPath);
        Entity = entity;
        EntityId = entityId;
        Field = field;
        FieldNumber = fieldNumber;
        Kind = kind;
        Purpose = purpose;
        LegalBasis = legalBasis;
        DefaultRetention = defaultRetention;
        RetentionFrom = retentionFrom;
        Retained = retained;
        Searchable = searchable;
        SubjectPath = new List<string>(subjectPath).AsReadOnly();
        SubjectRequired = subjectRequired;
        ExportExcluded = exportExcluded;
    }

    /// <summary>The class name of the entity (a class with inherited fields lists them under its own name).</summary>
    public string Entity { get; }

    /// <summary>The entity id.</summary>
    public EntityId EntityId { get; }

    /// <summary>The property name.</summary>
    public string Field { get; }

    /// <summary>The field number.</summary>
    public int FieldNumber { get; }

    /// <summary>Personal or confidential.</summary>
    public SpoPersonalDataKind Kind { get; }

    /// <summary>What the value is processed for, or null.</summary>
    public string? Purpose { get; }

    /// <summary>The legal basis; <see cref="SpoLegalBasis.Unspecified"/> when none is stated.</summary>
    public SpoLegalBasis LegalBasis { get; }

    /// <summary>The default retention that applies when no policy row does, or null.</summary>
    public SpoRetentionPeriod? DefaultRetention { get; }

    /// <summary>The name of the field the retention counts from: the declared one, or <c>CreatedAt</c>; null when the field has neither a purpose nor a retention.</summary>
    public string? RetentionFrom { get; }

    /// <summary>Whether the value stays readable after the person is erased.</summary>
    public bool Retained { get; }

    /// <summary>Whether the field can be searched for an exact value.</summary>
    public bool Searchable { get; }

    /// <summary>The names of the references that lead from the entity to the data subject; empty when the entity is the subject, and for confidential data.</summary>
    public IReadOnlyList<string> SubjectPath { get; }

    /// <summary>Whether a save needs a data subject for the value: true for personal data when the model keeps <c>SubjectRequired</c> on; false for confidential data.</summary>
    public bool SubjectRequired { get; }

    /// <summary>Whether the field is left out of the export of its person.</summary>
    public bool ExportExcluded { get; }
}
