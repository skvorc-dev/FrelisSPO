using System.Collections;
using System.Data.Common;
using System.Globalization;
using System.Text;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Diagnostics;

/// <summary>Redacts statement parameter values using the field link carried by the command (D-190).</summary>
internal sealed class ValueRedaction(ISqlDialect? dialect = null)
{
    internal const string Redacted = "<redacted>";
    internal const string Null = "NULL";
    internal const int MaxStringLength = 256;
    private const int MaxListItems = 10;

    /// <summary>The shown text of every parameter of a statement, in order.</summary>
    internal string[] Describe(SpoTraceOperation operation, DbCommand command)
    {
        var parameters = command.Parameters;
        if (parameters.Count == 0)
            return [];
        var raw = operation == SpoTraceOperation.Raw;
        var shown = new string[parameters.Count];
        for (var i = 0; i < shown.Length; i++)
        {
            var parameter = parameters[i];
            shown[i] = ShowParameter(parameter.Value, ParameterField.OfBound(parameter), raw);
        }
        return shown;
    }

    internal string ShowParameter(object? value, ParameterField? field, bool raw = false)
    {
        // Missing provenance has the same fail-closed treatment as a raw value. A raw SQL value can only be
        // shown when SpoSql.Loggable explicitly authorized that parameter.
        if (raw)
            return ReferenceEquals(field, ParameterField.LoggableRaw) ? Show(value, dialect) : Redacted;
        return field is { Property: { } property, IsSensitive: false } && property.ClrType != typeof(byte[])
            ? Show(value, dialect) : Redacted;
    }

    /// <summary>Formats one permitted value.</summary>
    /// <remarks><paramref name="dialect"/> is the one that made <paramref name="value"/>; it turns a stored <c>Guid</c> back into the model's.</remarks>
    internal static string Show(object? value, ISqlDialect? dialect = null)
    {
        if (value is null or DBNull)
            return Null;
        if (ValueMarks.Of(value) is { } shown)
            return shown switch
            {
                string name => Cut(name),
                IList models => Show(models), // A list the provider sent as one text contains the model's values.
                _ => Scalar(shown) ?? Redacted,
            };
        switch (value)
        {
            case string s:
                return "'" + Cut(s) + "'";
            case char c:
                return "'" + Cut(c.ToString()) + "'";
            case byte[]:
                return Redacted;
            case IList list:
                var items = new StringBuilder("[");
                for (var i = 0; i < Math.Min(list.Count, MaxListItems); i++)
                    items.Append(i == 0 ? "" : ", ").Append(Show(list[i], dialect));
                if (list.Count > MaxListItems)
                    items.Append(CultureInfo.InvariantCulture, $", <cut: {list.Count} items>");
                return items.Append(']').ToString();
            case Guid stored when dialect is not null:
                return Scalar(dialect.ModelGuid(stored)) ?? Redacted;
            default:
                return Scalar(value) ?? Redacted;
        }
    }

    // The types that are always shown; anything else is not known to be harmless.
    private static string? Scalar(object value) => value switch
    {
        bool b => b ? "true" : "false",
        Enum e => e.ToString(),
        byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal => ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture),
        Guid g => g.ToString("D"),
        DateTime or DateTimeOffset or DateOnly or TimeOnly => ((IFormattable)value).ToString("O", CultureInfo.InvariantCulture),
        TimeSpan t => t.ToString("c"),
        _ => null,
    };

    private static string Cut(string value)
    {
        if (value.Length <= MaxStringLength)
            return Printable(value);
        var length = char.IsHighSurrogate(value[MaxStringLength - 1]) ? MaxStringLength - 1 : MaxStringLength;
        return Printable(value[..length]) + string.Create(CultureInfo.InvariantCulture, $"<cut: {value.Length} characters>");
    }

    /// <summary>A name or value on one line: control, line-break and invisible formatting characters are escaped, so it cannot forge a log line.</summary>
    internal static string Printable(string value)
    {
        StringBuilder? escaped = null;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            var hidden = char.IsControl(c)
                || char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
            if (hidden)
            {
                escaped ??= new StringBuilder(value, 0, i, value.Length + 8);
                escaped.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:x4}");
            }
            else
                escaped?.Append(c);
        }
        return escaped?.ToString() ?? value;
    }
}
