namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>How the text of a searchable protected field is normalized before it is searched for (D-93).</summary>
/// <remarks>
/// <para>Declared by <see cref="SpoGdprAttribute.Normalize"/> and <see cref="SpoPrivacyAttribute.Normalize"/>. Only a
/// <see cref="string"/> field is normalized: with <c>Searchable</c> on another type, a value other than <see cref="None"/> is
/// a generator error (SPO0112).</para>
/// <para>The same normalization runs on a value that is written and on the constant of a query, so two texts match when their normalized bytes are equal.
/// No culture takes part. Experimental (D-64).</para>
/// </remarks>
public enum SpoNormalize
{
    /// <summary>The text as it is.</summary>
    None = 0,

    /// <summary>Without surrounding white space.</summary>
    Trim = 1,

    /// <summary>Without surrounding white space, in Unicode normalization form C and in invariant upper case (not a full case folding: the Turkish dotted and dotless i keep their identity).</summary>
    TrimCaseFold = 2,
}
