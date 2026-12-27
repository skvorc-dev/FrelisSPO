using System.Text;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Migrations;

/// <summary>Renders constants from a trusted raw migration operation without treating literals or comments as parameter slots.</summary>
internal static class MigrationScriptParameters
{
    internal static string Render(string sql, IReadOnlyDictionary<string, object?> parameters, ISqlDialect dialect, string provider)
    {
        if (parameters.Count == 0)
            return sql;

        var sqlite = provider == "SQLite";
        var postgreSql = provider == "PostgreSQL";
        var names = new Dictionary<string, string>(sqlite ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in parameters)
        {
            _ = new SqlIdentifier(name);
            var stored = value switch
            {
                bool flag when sqlite => flag ? 1L : 0L,
                int number when sqlite => (long)number,
                null or bool or int or long or double or string or byte[] => value,
                _ => throw new NotSupportedException(),
            };
            var literal = dialect.Literal(new SchemaColumn(name, SpoStorageType.String, true), stored);
            // A leading minus would join a minus before the placeholder into a comment (0-$x with -1 is 0--1).
            if (stored is long or int or double && literal.StartsWith('-'))
                literal = "(" + literal + ")";
            if (!names.TryAdd(name, literal))
                throw new NotSupportedException();
        }
        return Replace(sql, names, sqlite, postgreSql, includeNativeMarkers: true);
    }

    // Both server drivers accept @name. Change only the portable placeholders with a parameter on the command.
    internal static string ForServerCommand(string sql, IEnumerable<string> names, bool postgreSql)
    {
        var markers = names.ToDictionary(static name => name, static name => "@" + name, StringComparer.Ordinal);
        return markers.Count == 0 ? sql : Replace(sql, markers, sqlite: false, postgreSql, includeNativeMarkers: false);
    }

    private static string Replace(string sql, IReadOnlyDictionary<string, string> names, bool sqlite, bool postgreSql, bool includeNativeMarkers)
    {
        var result = new StringBuilder(sql.Length);
        for (var i = 0; i < sql.Length;)
        {
            var c = sql[i];
            var end = QuotedOrCommentEnd(sql, i, sqlite, postgreSql);
            if (end > i)
            {
                result.Append(sql, i, end - i);
                i = end;
                continue;
            }

            var marker = c == '$' || includeNativeMarkers &&
                (c == '@' && !sqlite || c == ':' && postgreSql && (i == 0 || sql[i - 1] != ':'));
            if (marker && (i == 0 || sql[i - 1] != c && !IdentifierPart(sql[i - 1])))
            {
                end = i + 1;
                while (end < sql.Length && IdentifierPart(sql[end]))
                    end++;
                if (end > i + 1 && names.TryGetValue(sql[(i + 1)..end], out var literal))
                {
                    result.Append(literal);
                    i = end;
                    continue;
                }
            }

            result.Append(c);
            i++;
        }
        return result.ToString();
    }

    private static bool IdentifierPart(char value) => char.IsAsciiLetterOrDigit(value) || value == '_';

    private static int QuotedOrCommentEnd(string sql, int index, bool sqlite, bool postgreSql)
    {
        var c = sql[index];
        var next = index + 1 < sql.Length ? sql[index + 1] : '\0';
        if (c == '-' && next == '-')
        {
            var newline = sql.IndexOfAny(['\r', '\n'], index + 2);
            return newline < 0 ? sql.Length : newline;
        }
        if (c == '/' && next == '*')
            return BlockCommentEnd(sql, index + 2, !sqlite);
        if (postgreSql && c == '$' && (index == 0 || !IdentifierPart(sql[index - 1])) && (next == '$' || char.IsAsciiLetter(next) || next == '_'))
        {
            var last = index + 1;
            while (last < sql.Length && IdentifierPart(sql[last]))
                last++;
            if (last < sql.Length && sql[last] == '$')
            {
                var tag = sql[index..(last + 1)];
                var close = sql.IndexOf(tag, last + 1, StringComparison.Ordinal);
                return close < 0 ? throw new NotSupportedException() : close + tag.Length;
            }
        }
        if (c is '\'' or '"' || !postgreSql && c == '[' || sqlite && c == '`')
        {
            var delimiter = c == '[' ? ']' : c;
            var canDoubleDelimiter = !sqlite || c != '[';
            var escapes = postgreSql && c == '\'' && index > 0 && sql[index - 1] is 'e' or 'E'
                && (index == 1 || !IdentifierPart(sql[index - 2]));
            for (var i = index + 1; i < sql.Length; i++)
            {
                if (escapes && sql[i] == '\\')
                    i++;
                else if (sql[i] == delimiter)
                {
                    if (!canDoubleDelimiter || i + 1 == sql.Length || sql[i + 1] != delimiter)
                        return i + 1;
                    i++;
                }
            }
            throw new NotSupportedException();
        }
        return index;
    }

    private static int BlockCommentEnd(string sql, int start, bool nested)
    {
        var depth = 1;
        for (var i = start; i + 1 < sql.Length; i++)
        {
            if (sql[i] == '*' && sql[i + 1] == '/')
            {
                if (--depth == 0)
                    return i + 2;
                i++;
            }
            else if (nested && sql[i] == '/' && sql[i + 1] == '*')
            {
                depth++;
                i++;
            }
        }
        throw new NotSupportedException();
    }
}
