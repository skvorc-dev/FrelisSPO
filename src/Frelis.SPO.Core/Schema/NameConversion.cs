using System.Text;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Schema;

/// <summary>Turns a C# name into a table or column name under a <see cref="SpoNamingConvention"/> (D-48, D-56).</summary>
/// <remarks>
/// <c>SnakeCase</c> breaks before an upper-case letter that follows a lower-case letter or a digit, and before the last
/// upper-case letter of an acronym (<c>HTTPServer</c> gives <c>http_server</c>, <c>Url2Fa</c> gives <c>url2_fa</c>).
/// <c>LowerCase</c> converts all letters to lower case without separators (<c>HTTPServer</c> gives <c>httpserver</c>, <c>Url2Fa</c> gives <c>url2fa</c>).
/// The result is validated as an identifier by the caller, so this only converts.
/// </remarks>
internal static class NameConversion
{
    public static string Apply(string clrName, SpoNamingConvention convention) => convention switch
    {
        SpoNamingConvention.SnakeCase => ToSnakeCase(clrName),
        SpoNamingConvention.LowerCase => clrName.ToLowerInvariant(),
        _ => clrName,
    };

    /// <summary>The column of a property: its explicit <c>[SpoColumn]</c> name, or the convention applied to its CLR name (D-52).</summary>
    public static string ColumnNameOf(PropertyMetadata property, SpoNamingConvention convention) =>
        property.ColumnName ?? Apply(property.ClrName, convention);

    private static string ToSnakeCase(string name)
    {
        var text = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var ch = name[i];
            if (i > 0 && char.IsUpper(ch) && StartsWord(name, i))
                text.Append('_');
            text.Append(char.ToLowerInvariant(ch));
        }
        return text.ToString();
    }

    private static bool StartsWord(string name, int i)
    {
        var previous = name[i - 1];
        if (char.IsLower(previous) || char.IsDigit(previous))
            return true;
        // An acronym ends where a lower-case letter follows: the S in HTTPServer.
        return char.IsUpper(previous) && i + 1 < name.Length && char.IsLower(name[i + 1]);
    }
}
