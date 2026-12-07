using System.Globalization;
using System.Text;

namespace Frelis.SPO.Abstractions.Entities;

/// <summary>Builds the combined <c>Id</c> of a grouped view from the columns of its group key (card P1.F19.2).</summary>
/// <remarks>
/// <para>
/// Used only in the definition of a view: <c>Id = SpoViewKey.Of(g.Key.CompanyId, g.Key.Year)</c>. The model translates the call into one
/// text the database builds from the parts, written the same way for every part list: the text of each part with <c>\</c> and <c>|</c> escaped
/// by a backslash, a missing value written <c>\N</c>, the parts joined by <c>|</c>. Two different lists of parts therefore never give the same
/// text, whatever characters the parts hold. The parts must be columns of the group key of a string, GUID, <see cref="int"/> or
/// <see cref="long"/> type.
/// </para>
/// <para>
/// That the key is unique is the developer's promise (a view has no primary key): paging by cursor needs it. Outside a definition the methods
/// give the same canonical text as the database for strings, numbers, and GUIDs (lowercase hyphenated <c>"D"</c> format on every provider).
/// </para>
/// </remarks>
public static class SpoViewKey
{
    /// <summary>The combined key of two parts.</summary>
    /// <typeparam name="T1">The type of the first part.</typeparam>
    /// <typeparam name="T2">The type of the second part.</typeparam>
    /// <param name="first">The first part.</param>
    /// <param name="second">The second part.</param>
    /// <returns>The canonical text of the parts.</returns>
    public static string Of<T1, T2>(T1 first, T2 second) => Join(first, second);

    /// <summary>The combined key of three parts.</summary>
    /// <typeparam name="T1">The type of the first part.</typeparam>
    /// <typeparam name="T2">The type of the second part.</typeparam>
    /// <typeparam name="T3">The type of the third part.</typeparam>
    /// <param name="first">The first part.</param>
    /// <param name="second">The second part.</param>
    /// <param name="third">The third part.</param>
    /// <returns>The canonical text of the parts.</returns>
    public static string Of<T1, T2, T3>(T1 first, T2 second, T3 third) => Join(first, second, third);

    /// <summary>The combined key of four parts.</summary>
    /// <typeparam name="T1">The type of the first part.</typeparam>
    /// <typeparam name="T2">The type of the second part.</typeparam>
    /// <typeparam name="T3">The type of the third part.</typeparam>
    /// <typeparam name="T4">The type of the fourth part.</typeparam>
    /// <param name="first">The first part.</param>
    /// <param name="second">The second part.</param>
    /// <param name="third">The third part.</param>
    /// <param name="fourth">The fourth part.</param>
    /// <returns>The canonical text of the parts.</returns>
    public static string Of<T1, T2, T3, T4>(T1 first, T2 second, T3 third, T4 fourth) => Join(first, second, third, fourth);

    private static string Join(params object?[] parts)
    {
        var text = new StringBuilder();
        for (var i = 0; i < parts.Length; i++)
        {
            if (i > 0)
                text.Append('|');
            if (parts[i] is null)
            {
                text.Append("\\N");
                continue;
            }
            var part = parts[i] is IFormattable formattable ? formattable.ToString(parts[i] is Guid ? "D" : null, CultureInfo.InvariantCulture) : parts[i]!.ToString()!;
            text.Append(part.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("|", "\\|", StringComparison.Ordinal));
        }
        return text.ToString();
    }
}
