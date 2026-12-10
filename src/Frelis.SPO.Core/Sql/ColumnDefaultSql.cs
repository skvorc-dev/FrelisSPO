using System.Text;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.Sql;

/// <summary>Checks and encloses trusted model SQL before a provider uses it as a column default.</summary>
internal static class ColumnDefaultSql
{
    internal static void ValidateModel(EntityMetadata entity, PropertyMetadata field, SpoColumnDefaultExpressions declared, string provider)
    {
        if (!entity.IsPersistent || BaseFieldNumbers.IsSystem(field.Number)
            || field.ReferencedType is not null || field.ValueType is not null || field.IsProtected || field.Sequential is not null)
            throw new SpoModelException(SpoModelException.ColumnDefaultInvalid, CoreMessages.ModelColumnDefaultInvalid(entity.ClrName, field.ClrName, provider, false));
        var expression = declared.ForProvider(provider);
        if (expression is null || !IsExpression(expression))
            throw new SpoModelException(SpoModelException.ColumnDefaultInvalid,
                CoreMessages.ModelColumnDefaultInvalid(entity.ClrName, field.ClrName, provider, expression is null));
    }

    // Migrations can be hand-written. Recheck their input before SQL generation, independently of model activation.
    internal static string? ForMigration(SpoMigrationColumn column, string provider, string table)
    {
        if (column.ColumnDefault is not { } declared)
            return null;
        var expression = declared.ForProvider(provider);
        if (column.DefaultValue is not null || expression is null || !IsExpression(expression))
            throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.Refused, provider, "ColumnDefault", table, column.Name);
        return expression.Trim();
    }

    internal static string Parenthesized(string expression) => "(" + expression + ")";

    internal static bool IsExpression(string expression)
    {
        if (expression.Length > 4096 || string.IsNullOrWhiteSpace(expression)
            || expression.Any(static c => char.IsControl(c) || c is '\u2028' or '\u2029'))
            return false;
        expression = WithoutOuterParens(expression);
        if (expression.Length == 0 || !CouldStartExpression(expression[0]) || !CouldEndExpression(expression[^1]))
            return false;
        var depth = 0;
        for (var i = 0; i < expression.Length; i++)
        {
            var c = expression[i];
            if (c is '\'' or '"')
            {
                if (!Quoted(expression, ref i))
                    return false;
                continue;
            }

            // Restrict alternative lexical modes and comments so the SQL parser sees the same tokens as this scanner.
            if (c is ';' or '\\' or '$' or '`' or '[' or ']' || char.IsControl(c) || c is '\u2028' or '\u2029')
                return false;
            if (i + 1 < expression.Length && (c == '-' && expression[i + 1] == '-' || c == '/' && expression[i + 1] == '*'))
                return false;
            if (c == '(')
                depth++;
            else if (c == ')')
            {
                if (--depth < 0)
                    return false;
            }
            else if (c == ',' && depth == 0)
                return false;
            else if (char.IsAsciiLetter(c) || c == '_')
            {
                var start = i;
                while (i + 1 < expression.Length && (char.IsAsciiLetterOrDigit(expression[i + 1]) || expression[i + 1] == '_'))
                    i++;
                var word = expression[start..(i + 1)].ToUpperInvariant();
                if (word is "SELECT" or "UNION" or "INSERT" or "UPDATE" or "DELETE" or "MERGE" or "CREATE" or "ALTER" or "DROP"
                    or "TRUNCATE" or "GRANT" or "REVOKE" or "EXEC" or "EXECUTE" or "PRAGMA" or "ATTACH" or "DETACH" or "GO")
                    return false;
            }
            else if (!char.IsAsciiDigit(c) && !" .,()+-*/%|&^~=<>!?:".Contains(c, StringComparison.Ordinal))
                return false;
        }
        return depth == 0;
    }

    private static bool CouldStartExpression(char c) => IsWord(c) || c is '\'' or '"' or '(' or '+' or '-' or '~' or '!' or '.';

    private static bool CouldEndExpression(char c) => IsWord(c) || c is '\'' or '"' or ')';

    private static bool Quoted(string expression, ref int end)
    {
        var quote = expression[end++];
        for (; end < expression.Length; end++)
        {
            var c = expression[end];
            if (c is ';' or '\\' || char.IsControl(c) || c is '\u2028' or '\u2029')
                return false;
            if (c != quote)
                continue;
            if (end + 1 == expression.Length || expression[end + 1] != quote)
                return true;
            end++;
        }
        return false;
    }

    private static string WithoutOuterParens(string expression)
    {
        var text = expression.Trim();
        while (text.Length > 1 && text[0] == '(' && text[^1] == ')')
        {
            var depth = 1;
            var i = 1;
            for (; i < text.Length && depth != 0; i++)
            {
                if (text[i] is '\'' or '"')
                {
                    if (!Quoted(text, ref i))
                        return text;
                }
                else if (text[i] == '(')
                    depth++;
                else if (text[i] == ')')
                    depth--;
            }
            if (i != text.Length)
                break;
            text = text[1..^1].Trim();
        }
        return text;
    }

    private static string Normalize(string expression)
    {
        var text = WithoutOuterParens(expression);
        var normalized = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '\'' or '"')
            {
                var start = i;
                if (!Quoted(text, ref i))
                    return text;
                normalized.Append(text.AsSpan(start, i - start + 1));
            }
            else if (!char.IsWhiteSpace(c))
                normalized.Append(char.ToUpperInvariant(c));
            else if (i > 0 && i + 1 < text.Length && IsWord(text[i - 1]))
            {
                while (i + 1 < text.Length && char.IsWhiteSpace(text[i + 1]))
                    i++;
                if (i + 1 < text.Length && IsWord(text[i + 1]))
                    normalized.Append(' ');
            }
        }
        return normalized.ToString();
    }

    private static bool IsWord(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    internal static bool Same(string? first, string? second) => first is null || second is null
        ? first == second : Normalize(first) == Normalize(second);

    private static bool SameImplicitCast(string expected, string actual, string postgresType)
    {
        var normalized = Normalize(actual);
        var type = postgresType.Split('(', 2)[0];
        var suffix = "::" + Normalize(type);
        return (normalized.EndsWith(suffix, StringComparison.Ordinal) && Same(expected, normalized[..^suffix.Length]))
            || (type == "character varying" && normalized.EndsWith("::TEXT", StringComparison.Ordinal) && Same(expected, normalized[..^6]));
    }

    internal static void WarnIfDifferent(SchemaTable table, SchemaColumn column, string? actual,
        SpoTraceScope trace, string? postgresType = null)
    {
        if (column.DefaultExpression is not { } expected || Same(expected, actual))
            return;
        // PostgreSQL renders an implicit cast to the column type for some literal defaults.
        if (postgresType is not null && actual is not null && SameImplicitCast(expected, actual, postgresType))
            return;
        trace.Sink.Message(SpoTraceEvent.ColumnDefaultDiffers, CoreMessages.ColumnDefaultDiffers(table.Name, column.Name));
    }
}
