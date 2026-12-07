namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Marks a persistent property as confidential data, such as a salary: a value that belongs to no data subject (D-93).</summary>
/// <remarks>
/// <para>The value is stored encrypted (AES-256-GCM, under the privacy key of its tenant or company) and is encrypted and decrypted on
/// the server only; it can no longer be used in a query (SPO1013). It grants and denies no access to anyone; that is the work of a
/// security rule. A model with such a field needs <c>UseTenantKeys</c> (SPO1333). An exact search comes with <c>Searchable</c>. Experimental (D-64).</para>
/// <para>The property types and the places it may stand are those of <see cref="SpoGdprAttribute"/>; one property carries only one
/// of the two. Personal data takes <see cref="SpoGdprAttribute"/>, which has a data subject and can keep a value on erasure.</para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoPrivacyAttribute : Attribute
{
    /// <summary>Whether the field can be searched for an exact value.</summary>
    public bool Searchable { get; set; }

    /// <summary>How the text of a searchable <see cref="string"/> field is normalized.</summary>
    public SpoNormalize Normalize { get; set; }

    /// <summary>What the value is processed for, as <see cref="SpoGdprAttribute.Purpose"/> (D-94). Retention covers confidential data too; exports never include it.</summary>
    public string? Purpose { get; set; }

    /// <summary>How long the value is kept, as <see cref="SpoGdprAttribute.Retention"/>; counted from the creation time of the row. Needs <see cref="Purpose"/>.</summary>
    /// <remarks>There is no <c>RetentionFrom</c>, <c>LegalBasis</c> or <c>ExportExclude</c> here: confidential data has no person and is never exported (SPO0175).</remarks>
    public string? Retention { get; set; }
}
