using System.Globalization;
using System.Text;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Resources;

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

    /// <summary>Parses an existing grouped-view key into its original typed parts, in key order.</summary>
    /// <param name="text">The canonical text produced by <see cref="SpoViewKey"/> or by the grouped view.</param>
    /// <param name="partTypes">The two to four part types, in the order used to build the key. Supported types are
    /// <see cref="Guid"/>, <see cref="string"/>, <see cref="int"/> and <see cref="long"/>, including nullable value types.</param>
    /// <returns>The parts, with null for a missing string or nullable value.</returns>
    /// <exception cref="SpoKeyTextException">The text is malformed or does not match the requested part types (SPO1505).</exception>
    public static IReadOnlyList<object?> Parse(string text, IReadOnlyList<Type> partTypes)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(partTypes);
        if (partTypes.Count is < 2 or > 4)
            throw Invalid();

        var values = new object?[partTypes.Count];
        var part = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                if (++i == text.Length)
                    throw Invalid();
                continue; // An escaped separator belongs to the current part.
            }
            if (text[i] != '|')
                continue;
            if (part == values.Length - 1)
                throw Invalid();
            values[part] = ParsePart(text.AsSpan(start, i - start), partTypes[part]);
            part++;
            start = i + 1;
        }
        if (part != values.Length - 1)
            throw Invalid();
        values[part] = ParsePart(text.AsSpan(start), partTypes[part]);
        return Array.AsReadOnly(values);
    }

    private static object? ParsePart(ReadOnlySpan<char> part, Type type)
    {
        if (type is null)
            throw Invalid();
        var nullableType = Nullable.GetUnderlyingType(type);
        var scalar = nullableType ?? type;
        if (scalar != typeof(string) && scalar != typeof(Guid) && scalar != typeof(int) && scalar != typeof(long))
            throw Invalid();

        if (part.SequenceEqual(@"\N"))
            return scalar == typeof(string) || nullableType is not null ? null : throw Invalid();
        if (scalar == typeof(string))
            return Unescape(part);

        var text = part.ToString();
        try
        {
            var key = SpoKeyValue.FromKeyText(text, scalar);
            if (string.Equals(key.ToKeyText(), text, StringComparison.Ordinal))
                return key.ValueAt(0);
        }
        catch (SpoKeyTextException)
        {
            // Report the grouped-view format without including the value.
        }
        throw Invalid();
    }

    private static string Unescape(ReadOnlySpan<char> part)
    {
        var escape = part.IndexOf('\\');
        if (escape < 0)
            return part.ToString();

        var result = new StringBuilder(part.Length);
        result.Append(part[..escape]);
        for (var i = escape; i < part.Length; i++)
        {
            var c = part[i];
            if (c == '\\')
            {
                if (++i == part.Length || part[i] is not ('\\' or '|'))
                    throw Invalid();
                c = part[i];
            }
            result.Append(c);
        }
        return result.ToString();
    }

    private static SpoKeyTextException Invalid() => new(AbstractionsMessages.ViewKeyTextInvalid);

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
