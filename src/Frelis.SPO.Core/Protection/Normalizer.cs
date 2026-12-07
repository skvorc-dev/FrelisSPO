using System.Text;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Core.Protection;

/// <summary>How the text of a searchable protected field is brought to one form before it is hashed (D-93, card P1.F16.5).</summary>
/// <remarks>
/// <para>The same function runs on a value that is written and on the constant of a query, so two texts match when their normalized bytes are equal and not
/// otherwise. Nothing depends on the culture of the thread or of the machine: <see cref="SpoNormalize.TrimCaseFold"/> is trim (the white space
/// <see cref="char.IsWhiteSpace(char)"/> knows), Unicode normalization form C, then <see cref="string.ToUpperInvariant"/>. Invariant upper case is not
/// a full case folding: the German sharp s stays as it is, and the dotted and the dotless i follow the invariant rules (<c>i</c> becomes <c>I</c>, the
/// dotless <c>ı</c> stays as it is, the dotted capital <c>İ</c> stays as it is).</para>
/// <para>Text that is not valid Unicode (a lone surrogate) is refused by the caller, which maps the <see cref="ArgumentException"/> to the value error without
/// quoting the text.</para>
/// </remarks>
internal static class Normalizer
{
    /// <summary>The normalized text.</summary>
    /// <exception cref="ArgumentException">The text is not valid Unicode (normalization form C refuses it). The message quotes it, so the caller does not pass it on.</exception>
    public static string Apply(string text, SpoNormalize normalize)
    {
        ArgumentNullException.ThrowIfNull(text);
        return normalize switch
        {
            SpoNormalize.None => text,
            SpoNormalize.Trim => text.Trim(),
            SpoNormalize.TrimCaseFold => text.Trim().Normalize(NormalizationForm.FormC).ToUpperInvariant(),
            _ => throw new ArgumentOutOfRangeException(nameof(normalize)),
        };
    }
}
