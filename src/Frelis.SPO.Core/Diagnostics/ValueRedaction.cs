using System.Collections;
using System.Data.Common;
using System.Globalization;
using System.Text;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Diagnostics;

/// <summary>
/// The text of parameter values for a data layer that switched them on (card P1.F23.4, D-190, option B): decided per statement, fail closed, from
/// the model's metadata and never from a parameter's name.
/// </summary>
/// <remarks>
/// <para>
/// Strings are shown only when the statement is for a class of the model that has nothing sensitive and its text names no table that holds
/// something sensitive. A class is sensitive when it has a protected (personal or confidential) field, a field excluded or masked in the audit,
/// or is security relevant (the security package's classes with their code hashes and grants); a view is sensitive when one of its sources is.
/// Every table that is not a table of a class without these is treated the same way: key tables, audit tables, request log, sequences, and any
/// table the model does not know. Naming the table in the text catches joins, sub-queries and paths without asking the query translator.
/// </para>
/// <para>
/// In every statement binary values are redacted, numbers, booleans, <c>Guid</c>, dates and enums are shown, and a string longer than
/// <see cref="MaxStringLength"/> characters is cut. A value of a raw statement is redacted unless the caller wrapped it in <c>SpoSql.Loggable</c>.
/// A value of a type not listed here is redacted.
/// </para>
/// </remarks>
internal sealed class ValueRedaction
{
    internal const string Redacted = "<redacted>";
    internal const string Null = "NULL";
    internal const int MaxStringLength = 256;
    private const int MaxListItems = 10;

    private readonly HashSet<string> cleanEntities;
    private readonly HashSet<string> sensitiveTables;

    // Names with a character the word scan of a statement cannot follow are looked for as a substring.
    private readonly string[] oddTables;

    // The dialect that put the values into their stored form; null shows them as they are.
    private readonly ISqlDialect? dialect;

    internal ValueRedaction(IEnumerable<string> cleanEntities, IEnumerable<string> sensitiveTables, ISqlDialect? dialect = null)
    {
        this.dialect = dialect;
        this.cleanEntities = new HashSet<string>(cleanEntities, StringComparer.Ordinal);
        this.sensitiveTables = new HashSet<string>(sensitiveTables, StringComparer.OrdinalIgnoreCase);
        oddTables = [.. this.sensitiveTables.Where(static name => !name.All(IsWordChar))];
    }

    /// <summary>Reads the model once: which classes are clean, and which table names make a statement redact its text.</summary>
    internal static ValueRedaction For(IReadOnlyCollection<EntityInfo> entities, IEnumerable<string> allTables,
        IEnumerable<(string Table, string First, string Second)> links, IReadOnlyList<(string Entity, string Name, string Select)>? views = null,
        ISqlDialect? dialect = null)
    {
        var known = new Dictionary<EntityInfo, bool>();
        var clean = new List<string>();
        var cleanTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sensitive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var info in entities)
        {
            if (IsSensitive(info, known))
            {
                sensitive.UnionWith(TablesOf(info));
                continue;
            }
            clean.Add(info.Metadata.ClrName);
            cleanTables.UnionWith(TablesOf(info));
        }
        var names = new HashSet<string>(clean, StringComparer.Ordinal);
        foreach (var (table, first, second) in links)
            if (names.Contains(first) && names.Contains(second))
                cleanTables.Add(table);
        sensitive.UnionWith(allTables.Where(name => !cleanTables.Contains(name)));
        var rule = new ValueRedaction(clean, sensitive, dialect);
        rule.JudgeViews(views ?? []);
        return rule;
    }

    /// <summary>A view is also judged by its own SELECT, whatever its recorded sources say; again while that makes another view sensitive.</summary>
    internal void JudgeViews(IReadOnlyList<(string Entity, string Name, string Select)> views)
    {
        for (var found = true; found;)
        {
            found = false;
            foreach (var (entity, name, select) in views)
                if (cleanEntities.Contains(entity) && NamesSensitiveTable(select))
                {
                    cleanEntities.Remove(entity);
                    sensitiveTables.Add(name);
                    found = true;
                }
        }
    }

    private static IEnumerable<string> TablesOf(EntityInfo info)
    {
        var tables = new List<SchemaTable?> { info.Table, info.Table.StoredTable, info.Table.ReadAs };
        foreach (var level in info.Levels ?? [])
        {
            tables.Add(level.Table);
            tables.Add(level.Table.StoredTable);
        }
        return tables.OfType<SchemaTable>().Select(static table => table.Name);
    }

    private static bool IsSensitive(EntityInfo info, Dictionary<EntityInfo, bool> known)
    {
        if (known.TryGetValue(info, out var answer))
            return answer;
        known[info] = true; // a cycle of views stays on the safe side
        answer = info.HasProtected || info.Metadata.SecurityRelevant || info.Metadata.Properties.Any(IsSensitive)
            || (info.IsView && (info.ViewSourceEntities is not { Count: > 0 } sources || sources.Any(source => IsSensitive(source, known))));
        known[info] = answer;
        return answer;
    }

    // File content has no metadata of its own yet (step F5d); whatever it adds must be named here. Its bytes are binary and redacted already.
    private static bool IsSensitive(PropertyMetadata property) =>
        property.IsProtected || property.AuditTreatment is not null || (property.ValueType is { } value && value.Members.Any(IsSensitive));

    /// <summary>Whether the strings of this statement may be shown.</summary>
    internal bool ShowsText(string? entity, string sql) => entity is not null && cleanEntities.Contains(entity) && !NamesSensitiveTable(sql);

    private bool NamesSensitiveTable(string sql)
    {
        var words = sensitiveTables.GetAlternateLookup<ReadOnlySpan<char>>();
        var i = 0;
        while (i < sql.Length)
        {
            if (!IsWordChar(sql[i]))
            {
                i++;
                continue;
            }
            var start = i;
            while (i < sql.Length && IsWordChar(sql[i]))
                i++;
            if (words.Contains(sql.AsSpan(start, i - start)))
                return true;
        }
        foreach (var name in oddTables)
            if (sql.Contains(name, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>The shown text of every parameter of a statement, in order.</summary>
    internal string[] Describe(SpoTraceOperation operation, string? entity, DbCommand command)
    {
        var parameters = command.Parameters;
        if (parameters.Count == 0)
            return [];
        var raw = operation == SpoTraceOperation.Raw;
        var text = !raw && ShowsText(entity, command.CommandText);
        var values = new string[parameters.Count];
        for (var i = 0; i < values.Length; i++)
            values[i] = Show(parameters[i].Value, text, raw, dialect);
        return values;
    }

    /// <summary>One value as it may be shown. <paramref name="text"/>: strings of this statement may be shown; <paramref name="raw"/>: a raw statement.</summary>
    /// <remarks><paramref name="dialect"/> is the one that made <paramref name="value"/>; it turns a stored <c>Guid</c> back into the model's.</remarks>
    internal static string Show(object? value, bool text, bool raw, ISqlDialect? dialect = null)
    {
        if (value is null or DBNull)
            return Null;
        var mark = ValueMarks.Of(value);
        if (raw || mark is { IsRaw: true })
        {
            if (mark is not { IsLoggable: true })
                return Redacted;
            text = true;
        }
        if (mark?.Shown is { } shown)
            return shown switch
            {
                string name => Cut(name),
                IList models => Show(models, text, raw: false), // a list the provider sent as one text; already the model's values
                _ => Scalar(shown) ?? Redacted,
            };
        switch (value)
        {
            case string s:
                return text ? "'" + Cut(s) + "'" : Redacted;
            case char c:
                return text ? "'" + Cut(c.ToString()) + "'" : Redacted;
            case byte[]:
                return Redacted;
            case IList list:
                var items = new StringBuilder("[");
                for (var i = 0; i < Math.Min(list.Count, MaxListItems); i++)
                    items.Append(i == 0 ? "" : ", ").Append(Show(list[i], text, raw, dialect));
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
