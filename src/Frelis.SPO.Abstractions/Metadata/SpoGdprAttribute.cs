namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Marks a persistent property as personal data: a value that belongs to one person, its data subject (D-93).</summary>
/// <remarks>
/// <para>The value is stored encrypted (AES-256-GCM) under the key of its data subject, or under the retention key with
/// <c>Retain</c>; it is encrypted and decrypted on the server only, and can no longer be used in a query (SPO1013). A model with
/// such a field needs <c>UseTenantKeys</c> (SPO1333). Without a data subject a save fails (SPO1335) unless the model turns
/// <c>SubjectRequired</c> off. An exact search comes with <c>Searchable</c>. Experimental (D-64).</para>
/// <para>The property is a field of an entity class or of a <c>[SpoBaseClass]</c> class, of type <see cref="string"/>,
/// <see cref="int"/>, <see cref="long"/>, <see cref="decimal"/>, <see cref="double"/>, <see cref="bool"/>, <see cref="Guid"/>,
/// <see cref="DateOnly"/>, <see cref="DateTime"/>, <see cref="DateTimeOffset"/>, an enum or <c>byte[]</c>, nullable or not. It is
/// not <c>Id</c>, a reference, a key property, a sequential number or one of its series fields, and it cannot also carry
/// <see cref="SpoPrivacyAttribute"/>.</para>
/// <para><b>The data subject</b> of the value is the object itself when its class is a data subject
/// (<see cref="SpoDataSubjectAttribute"/>). Otherwise it is found through the only path of at most three references from the
/// class to a data-subject class; a path ends at the first data subject it reaches and does not visit a class twice. With
/// several paths <see cref="SubjectVia"/> names the first reference; with none the build or the activation fails.</para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoGdprAttribute : Attribute
{
    /// <summary>Whether the value is kept readable when the person is erased, for data the law requires to keep, such as the name on an invoice.</summary>
    public bool Retain { get; set; }

    /// <summary>Whether the field can be searched for an exact value.</summary>
    public bool Searchable { get; set; }

    /// <summary>How the text of a searchable <see cref="string"/> field is normalized.</summary>
    public SpoNormalize Normalize { get; set; }

    /// <summary>The reference of the class that leads to the data subject when several do, or null. Use <c>nameof</c>.</summary>
    /// <remarks>On a field of a class that is itself a data subject it is an error: the subject is then the object.</remarks>
    public string? SubjectVia { get; set; }

    /// <summary>What the value is processed for: a stable identifier of letters, digits and dots, at most 64 characters (D-94). It is the key the retention policy rows use.</summary>
    /// <remarks>Checked by the generator (SPO0170). Fields with the same purpose agree on <see cref="Retention"/> and <see cref="LegalBasis"/> (SPO0176); two purposes that differ only by case are refused (SPO0177).</remarks>
    public string? Purpose { get; set; }

    /// <summary>How long the value is kept, as <c>P&lt;n&gt;Y&lt;n&gt;M&lt;n&gt;D</c> or <c>P&lt;n&gt;W</c> (D-94): the default when no retention policy row applies. Needs <see cref="Purpose"/>.</summary>
    /// <remarks>See <see cref="SpoRetentionPeriod"/>. Nothing erases data by itself: the retention search of step F17 only reports (SPO0171, SPO0172).</remarks>
    public string? Retention { get; set; }

    /// <summary>The date field the retention counts from, or null for the creation time of the row (<c>CreatedAt</c>). Use <c>nameof</c>.</summary>
    /// <remarks>A stored <see cref="DateOnly"/>, <see cref="DateTime"/> or <see cref="DateTimeOffset"/> field of the same class that is not itself protected; a null value never expires. A class without <c>CreatedAt</c> (a lite object) must name one (SPO0173, SPO0174).</remarks>
    public string? RetentionFrom { get; set; }

    /// <summary>The legal basis of the processing, for the record of processing and exports (D-94); <see cref="SpoLegalBasis.Unspecified"/> when not stated.</summary>
    public SpoLegalBasis LegalBasis { get; set; }

    /// <summary>Whether the field is left out of the export of its data subject (D-94). It is the application's responsibility to decide that this is lawful.</summary>
    public bool ExportExclude { get; set; }
}
