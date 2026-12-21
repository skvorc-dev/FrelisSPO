namespace Frelis.SPO.Tooling;

internal static class SqliteDdl
{
    internal static string? IndexPredicate(string? sql)
    {
        if (sql is null)
            return null;
        var where = FindKeyword(sql, "WHERE", topLevel: true);
        return where < 0 ? null : sql[(where + 5)..].Trim().TrimEnd(';').TrimEnd();
    }

    // SQLite records the original DDL, so spaces, comments and quoted names can appear before the real WHERE clause.
    internal static int FindKeyword(string? sql, string keyword, bool topLevel)
    {
        if (sql is null)
            return -1;

        var depth = 0;
        for (var index = 0; index < sql.Length;)
        {
            var character = sql[index];
            var next = index + 1 < sql.Length ? sql[index + 1] : '\0';
            switch (character)
            {
                case '\'' or '"' or '`' or '[':
                    index = QuotedEnd(sql, index, character);
                    continue;
                case '-' when next == '-':
                    var newline = sql.IndexOfAny(['\n', '\r'], index + 2);
                    index = newline < 0 ? sql.Length : newline;
                    continue;
                case '/' when next == '*':
                    var end = sql.IndexOf("*/", index + 2, StringComparison.Ordinal);
                    index = end < 0 ? sql.Length : end + 2;
                    continue;
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    break;
                default:
                    if (Word(character))
                    {
                        var start = index++;
                        while (index < sql.Length && Word(sql[index]))
                            index++;
                        if ((!topLevel || depth == 0) &&
                            sql.AsSpan(start, index - start).Equals(keyword, StringComparison.OrdinalIgnoreCase))
                            return start;
                        continue;
                    }
                    break;
            }
            index++;
        }
        return -1;
    }

    private static int QuotedEnd(string sql, int index, char quote)
    {
        var end = quote == '[' ? ']' : quote;
        for (var position = index + 1; position < sql.Length; position++)
        {
            if (sql[position] != end)
                continue;
            if (quote == '[' || position + 1 == sql.Length || sql[position + 1] != end)
                return position + 1;
            position++;
        }
        return sql.Length;
    }

    // SQLite takes every non-ASCII character as part of an unquoted identifier (the tokenizer's IdChar), emoji included.
    private static bool Word(char character) => character > '\x7f' || char.IsAsciiLetterOrDigit(character) || character is '_' or '$';
}
