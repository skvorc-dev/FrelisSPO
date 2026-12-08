using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Core.Query;

/// <summary>A token of the text grammar: its kind, where it starts, its text (a name, a literal's content, a number) and its keyword.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Position">The zero-based offset of its first character.</param>
/// <param name="Text">The name, the unescaped content of a text literal, or the number; null for punctuation.</param>
/// <param name="Keyword">The lower-case keyword when the token is a word of the grammar; null otherwise.</param>
internal readonly record struct FilterToken(SpoFilterTokenKind Kind, int Position, string? Text, string? Keyword = null)
{
    /// <summary>Whether the token is the keyword <paramref name="word"/>.</summary>
    public bool Is(string word) => Keyword == word;
}

/// <summary>
/// The hand-written lexer of the filter and sort grammar (card P1.F18.5, D-91): names and dotted paths, single-quoted text with
/// <c>''</c>, invariant numbers, <c>?</c>, parentheses and commas. No regular expressions. Tokens are read on demand, so a limit stops the
/// reading at the place it is crossed.
/// </summary>
internal sealed class FilterLexer
{
    private static readonly HashSet<string> Keywords =
    [
        "and", "or", "not", "eq", "ne", "gt", "ge", "lt", "le", "contains", "startswith", "endswith", "in", "null", "true", "false", "asc", "desc",
    ];

    internal static bool IsKeyword(string value) => Keywords.Contains(value.ToLowerInvariant());

    private readonly string text;
    private readonly int maxLiteral;
    private readonly List<FilterToken> ahead = [];
    private int offset;

    public FilterLexer(string text, SpoFilterOptions options)
    {
        // The whole input is in memory already, so its length is checked before a single token is read.
        if (text.Length > options.MaxInputLength)
            throw new SpoFilterSyntaxException(options.MaxInputLength, SpoFilterTokenKind.Character, SpoFilterSyntaxError.InputTooLong);
        this.text = text;
        maxLiteral = options.MaxLiteralLength;
    }

    /// <summary>The token <paramref name="index"/> places ahead, without consuming it.</summary>
    public FilterToken Peek(int index = 0)
    {
        while (ahead.Count <= index)
            ahead.Add(Read());
        return ahead[index];
    }

    /// <summary>Consumes and returns the next token.</summary>
    public FilterToken Next()
    {
        var token = Peek();
        ahead.RemoveAt(0);
        return token;
    }

    private FilterToken Read()
    {
        while (offset < text.Length && text[offset] is ' ' or '\t' or '\r' or '\n')
            offset++;
        if (offset >= text.Length)
            return new(SpoFilterTokenKind.End, text.Length, null);

        var start = offset;
        var c = text[offset];
        switch (c)
        {
            case '(':
                offset++;
                return new(SpoFilterTokenKind.OpenParenthesis, start, null);
            case ')':
                offset++;
                return new(SpoFilterTokenKind.CloseParenthesis, start, null);
            case ',':
                offset++;
                return new(SpoFilterTokenKind.Comma, start, null);
            case '?':
                offset++;
                return new(SpoFilterTokenKind.Placeholder, start, null);
            case '\'':
                return String(start);
        }
        if (char.IsAsciiDigit(c) || (c == '-' && offset + 1 < text.Length && char.IsAsciiDigit(text[offset + 1])))
            return Number(start);
        if (IsNameStart(c))
            return Name(start);
        // ; " -- /* * = and everything else: not a token of the grammar.
        throw new SpoFilterSyntaxException(start, SpoFilterTokenKind.Character, SpoFilterSyntaxError.UnexpectedToken);
    }

    private FilterToken String(int start)
    {
        offset++; // the opening quote
        var content = new System.Text.StringBuilder();
        while (true)
        {
            if (offset >= text.Length)
                throw new SpoFilterSyntaxException(start, SpoFilterTokenKind.String, SpoFilterSyntaxError.UnterminatedString);
            var c = text[offset];
            if (c == '\'')
            {
                if (offset + 1 < text.Length && text[offset + 1] == '\'')
                {
                    Append(content, '\'');
                    offset += 2;
                    continue;
                }
                offset++;
                return new(SpoFilterTokenKind.String, start, content.ToString());
            }
            Append(content, c);
            offset++;
        }
    }

    private void Append(System.Text.StringBuilder content, char c)
    {
        // Checked per character, so a long literal stops the lexer here and the rest is never read.
        if (content.Length >= maxLiteral)
            throw new SpoFilterSyntaxException(offset, SpoFilterTokenKind.String, SpoFilterSyntaxError.LiteralTooLong);
        content.Append(c);
    }

    private FilterToken Number(int start)
    {
        if (text[offset] == '-')
            Advance(start, SpoFilterTokenKind.Number);
        Digits(start);
        if (offset < text.Length && text[offset] == '.')
        {
            Advance(start, SpoFilterTokenKind.Number);
            if (offset >= text.Length || !char.IsAsciiDigit(text[offset]))
                throw new SpoFilterSyntaxException(start, SpoFilterTokenKind.Number, SpoFilterSyntaxError.InvalidNumber);
            Digits(start);
        }
        if (offset < text.Length && text[offset] is 'e' or 'E')
        {
            Advance(start, SpoFilterTokenKind.Number);
            if (offset < text.Length && text[offset] is '+' or '-')
                Advance(start, SpoFilterTokenKind.Number);
            if (offset >= text.Length || !char.IsAsciiDigit(text[offset]))
                throw new SpoFilterSyntaxException(start, SpoFilterTokenKind.Number, SpoFilterSyntaxError.InvalidNumber);
            Digits(start);
        }
        // 5abc, 1.2.3: a number runs straight into another word.
        if (offset < text.Length && (IsNamePart(text[offset]) || text[offset] == '.'))
            throw new SpoFilterSyntaxException(start, SpoFilterTokenKind.Number, SpoFilterSyntaxError.InvalidNumber);
        return new(SpoFilterTokenKind.Number, start, text[start..offset]);
    }

    private void Digits(int start)
    {
        while (offset < text.Length && char.IsAsciiDigit(text[offset]))
            Advance(start, SpoFilterTokenKind.Number);
    }

    private FilterToken Name(int start)
    {
        while (true)
        {
            while (offset < text.Length && IsNamePart(text[offset]))
                Advance(start, SpoFilterTokenKind.Name);
            // A dot continues the path only when a name follows it.
            if (offset + 1 < text.Length && text[offset] == '.' && IsNameStart(text[offset + 1]))
            {
                Advance(start, SpoFilterTokenKind.Name);
                continue;
            }
            break;
        }
        var name = text[start..offset];
        // Keywords are ASCII only: a non-ASCII letter whose case mapping lands on ASCII (the Turkish dotless i) is never a keyword.
        if (!name.Contains('.') && System.Text.Ascii.IsValid(name) && IsKeyword(name))
            return new(SpoFilterTokenKind.Keyword, start, name, name.ToLowerInvariant());
        return new(SpoFilterTokenKind.Name, start, name);
    }

    private void Advance(int start, SpoFilterTokenKind kind)
    {
        if (offset - start >= maxLiteral)
            throw new SpoFilterSyntaxException(offset, kind, SpoFilterSyntaxError.LiteralTooLong);
        offset++;
    }

    private static bool IsNameStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c == '_';
}
