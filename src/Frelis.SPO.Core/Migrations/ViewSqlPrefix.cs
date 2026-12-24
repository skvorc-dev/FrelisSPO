using System.Text.RegularExpressions;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Migrations;

internal static partial class ViewSqlPrefix
{
    internal const string Token = "{prefix}";

    internal static string Expand(string select, string? prefix)
    {
        if (!select.Contains(Token, StringComparison.Ordinal))
            return select;
        prefix = string.IsNullOrEmpty(prefix) ? string.Empty : new SqlIdentifier(prefix).Value;
        return PrefixOrQuotedText().Replace(select, match => match.Value[0] == '\''
            ? match.Value
            : match.Value.Replace(Token, prefix, StringComparison.Ordinal));
    }

    // A scaffolded SELECT can contain the token as literal data, including inside an escaped string.
    [GeneratedRegex("'(?:[^']|'')*'|\"(?:[^\"]|\"\")*\"|\\[(?:[^\\]]|\\]\\])*\\]|\\{prefix\\}")]
    private static partial Regex PrefixOrQuotedText();
}
