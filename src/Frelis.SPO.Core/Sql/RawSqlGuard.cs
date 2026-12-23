using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Sql;

/// <summary>
/// The keyword guard of raw reads (D-136, card P1.F21.3a): a cheap guard against mistakes, <b>not the security boundary</b> — that is the
/// database's own read-only switch. It may refuse a statement it cannot read with certainty, and must never let a second statement through.
/// </summary>
/// <remarks>
/// After whitespace and comments the text must start with <c>SELECT</c> or <c>WITH</c>; a <c>;</c> outside of literals, quoted identifiers
/// (<c>"…"</c>, <c>[…]</c>) and comments may only be followed by trivia; <c>INTO</c> is refused (it creates a table in
/// <c>SELECT … INTO</c>); a PostgreSQL dollar-quoted string, an <c>E'…'</c> escape string and anything unterminated are refused. Holes are
/// parameters and never text, so only the application's own text is scanned; a hole stands as <c>?</c>.
/// </remarks>
internal static class RawSqlGuard
{
    public static void Check(IReadOnlyList<RawPart> parts) => Check(parts, write: false);

    internal static void CheckSelect(string sql) => Scan(sql, write: false, selectOnly: true);

    /// <summary>
    /// The same guard for a raw write (card P1.F22.4): the text must start with <c>INSERT</c>, <c>UPDATE</c>, <c>DELETE</c>, <c>MERGE</c>,
    /// <c>REPLACE</c> or <c>WITH</c>; a statement that changes the schema (<c>CREATE</c>, <c>ALTER</c>, <c>DROP</c>, <c>TRUNCATE</c>) or any
    /// other first word is refused, and so is a second statement. <c>INTO</c> is fine here.
    /// </summary>
    public static void Check(IReadOnlyList<RawPart> parts, bool write)
    {
        var text = new StringBuilder();
        foreach (var part in parts)
            text.Append(part is RawText t ? t.Text : "?");
        Scan(text.ToString(), write);
    }

    /// <summary>A hash of the statement text with holes as <c>?</c>: it names a statement in a report without carrying the text or a value.</summary>
    public static string Hash(IReadOnlyList<RawPart> parts) => Describe(parts).Hash;

    /// <summary>The hash of <see cref="Hash"/> and the length of the same text.</summary>
    public static (string Hash, int Length) Describe(IReadOnlyList<RawPart> parts)
    {
        var text = new StringBuilder();
        foreach (var part in parts)
            text.Append(part is RawText t ? t.Text : "?");
        return (Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16], text.Length);
    }

    private static void Scan(string sql, bool write, bool selectOnly = false)
    {
        var i = 0;
        var first = true;
        var ended = false;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }
            if (c == '-' && Next(sql, i) == '-')
            {
                var end = sql.IndexOf('\n', i);
                i = end < 0 ? sql.Length : end;
                continue;
            }
            if (c == '/' && Next(sql, i) == '*')
            {
                i = SkipBlockComment(sql, i, write);
                continue;
            }
            if (ended)
                throw Refused("one statement only", write);
            if (c == '`')
                throw Refused("a backtick is not allowed (it quotes in one database and is an operator in another)", write);
            if (c is '\'' or '"' || c == '[')
            {
                if (c == '\'' && i > 0 && sql[i - 1] is 'E' or 'e' && (i < 2 || !IsWordChar(sql[i - 2])))
                    throw Refused("an escape string (E'…') is not allowed", write);
                if (first)
                    throw Refused(write ? WriteStartRule : StartRule, write);
                i = SkipQuoted(sql, i, c == '[' ? ']' : c, write);
                continue;
            }
            if (c == '$' && IsDollarQuote(sql, i))
                throw Refused("a dollar-quoted string is not allowed", write);
            if (c == ';')
            {
                if (first)
                    throw Refused(write ? WriteStartRule : StartRule, write);
                ended = true;
                i++;
                continue;
            }
            if (IsWordChar(c))
            {
                var start = i;
                while (i < sql.Length && IsWordChar(sql[i]))
                    i++;
                var word = sql.AsSpan(start, i - start);
                if (first)
                {
                    if (write)
                    {
                        if (!IsWriteStart(word))
                            throw Refused(WriteStartRule, write);
                    }
                    else if (!word.Equals("SELECT", StringComparison.OrdinalIgnoreCase)
                        && (selectOnly || !word.Equals("WITH", StringComparison.OrdinalIgnoreCase)))
                        throw Refused(selectOnly ? "a development read starts with SELECT" : StartRule, write);
                    first = false;
                }
                else if (write && IsSchemaWord(word))
                    throw Refused("a schema or control word (CREATE, ALTER, DROP, TRUNCATE, EXEC, GRANT, REVOKE, ATTACH, PRAGMA) is not allowed anywhere in the text: migrations own the schema, and SQL Server runs a second statement without a ;", write);
                else if (!write && word.Equals("INTO", StringComparison.OrdinalIgnoreCase))
                    throw Refused("INTO is not allowed (SELECT … INTO creates a table)");
                continue;
            }
            if (first)
                throw Refused(write ? WriteStartRule : StartRule, write);
            i++;
        }
        if (first)
            throw Refused(write ? WriteStartRule : StartRule, write);
    }

    private const string StartRule = "a raw read starts with SELECT or WITH";
    private const string WriteStartRule = "a raw write starts with INSERT, UPDATE, DELETE, MERGE, REPLACE or WITH (never a schema statement: migrations own the schema)";

    private static bool IsSchemaWord(ReadOnlySpan<char> word) =>
        word.Equals("CREATE", StringComparison.OrdinalIgnoreCase) || word.Equals("ALTER", StringComparison.OrdinalIgnoreCase)
        || word.Equals("DROP", StringComparison.OrdinalIgnoreCase) || word.Equals("TRUNCATE", StringComparison.OrdinalIgnoreCase)
        || word.Equals("EXEC", StringComparison.OrdinalIgnoreCase) || word.Equals("EXECUTE", StringComparison.OrdinalIgnoreCase)
        || word.Equals("GRANT", StringComparison.OrdinalIgnoreCase) || word.Equals("REVOKE", StringComparison.OrdinalIgnoreCase)
        || word.Equals("ATTACH", StringComparison.OrdinalIgnoreCase) || word.Equals("PRAGMA", StringComparison.OrdinalIgnoreCase);

    private static bool IsWriteStart(ReadOnlySpan<char> word) =>
        word.Equals("INSERT", StringComparison.OrdinalIgnoreCase) || word.Equals("UPDATE", StringComparison.OrdinalIgnoreCase)
        || word.Equals("DELETE", StringComparison.OrdinalIgnoreCase) || word.Equals("MERGE", StringComparison.OrdinalIgnoreCase)
        || word.Equals("REPLACE", StringComparison.OrdinalIgnoreCase) || word.Equals("WITH", StringComparison.OrdinalIgnoreCase);

    private static char Next(string sql, int i) => i + 1 < sql.Length ? sql[i + 1] : '\0';

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '#' || c == '@';

    // $$ or $tag$ (letters, digits, underscore; not starting with a digit), as PostgreSQL reads them; $p0 and $1 are parameters, not strings.
    private static bool IsDollarQuote(string sql, int i)
    {
        var j = i + 1;
        if (j < sql.Length && sql[j] == '$')
            return true;
        if (j >= sql.Length || !(char.IsLetter(sql[j]) || sql[j] == '_'))
            return false;
        while (j < sql.Length && (char.IsLetterOrDigit(sql[j]) || sql[j] == '_'))
            j++;
        return j < sql.Length && sql[j] == '$';
    }

    // The end of a quoted run; a doubled closing character is inside it. Unterminated is refused.
    private static int SkipQuoted(string sql, int start, char close, bool write)
    {
        var i = start + 1;
        while (i < sql.Length)
        {
            if (sql[i] == close)
            {
                if (Next(sql, i) == close)
                {
                    i += 2;
                    continue;
                }
                return i + 1;
            }
            i++;
        }
        throw Refused("an unterminated literal, identifier or comment", write);
    }

    // Block comments do not nest in SQLite and do in PostgreSQL and SQL Server, so a comment that opens another one is refused: the guard
    // and the database would read the rest of the text differently.
    private static int SkipBlockComment(string sql, int start, bool write)
    {
        var i = start + 2;
        while (i < sql.Length)
        {
            if (sql[i] == '/' && Next(sql, i) == '*')
                throw Refused("a nested comment is not allowed", write);
            if (sql[i] == '*' && Next(sql, i) == '/')
                return i + 2;
            i++;
        }
        throw Refused("an unterminated literal, identifier or comment", write);
    }

    private static SpoObjectSpaceException Refused(string reason, bool write = false) =>
        new(SpoObjectSpaceException.RawSqlRefused, CoreMessages.ObjectSpaceRawSqlRefused((write ? "the raw write rule: " : "the read-only rule: ") + reason));
}
