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
        return PrefixOrQuotedText().Replace(select, match => match.Value[0] is '"' or '[' or '{'
            ? match.Value.Replace(Token, prefix, StringComparison.Ordinal)
            : match.Value);
    }

    // The token is replaced as a name or inside a quoted one. A SELECT can hold it as data too: in a string, also in PostgreSQL's E'…' and $tag$…$tag$,
    // or in a comment (nested or not, by the database), whose quotes open nothing. A bracket behind a name or another bracket is an array of PostgreSQL, not a quoted name.
    [GeneratedRegex("""
        --[^\r\n]*
        | /\*(?>(?<open>/\*)|(?<-open>\*/)|(?!/\*|\*/).)*(?(open)(?!))\*/
        | /\*.*?\*/
        | (?<!\w)[eE]'(?:[^'\\]|\\.|'')*'
        | '(?:[^']|'')*'
        | (?<![\w$])\$(?<tag>(?:[^\W\d]\w*)?)\$.*?\$\k<tag>\$
        | "(?:[^"]|"")*"
        | (?<![\w\]])\[(?:[^\]]|\]\])*\]
        | \{prefix\}
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.Singleline)]
    private static partial Regex PrefixOrQuotedText();
}
