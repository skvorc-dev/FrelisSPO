using System.Collections.Immutable;
using System.Globalization;
using Frelis.SPO.Generators;

namespace Frelis.SPO.Generators.Registry;

/// <summary>What one read of the registry file found: the registry, or the text offset and the reason key of the first shape violation.</summary>
/// <param name="Registry">The records in the file's order; null when the file is malformed.</param>
/// <param name="Offset">Where the first violation is; 0 when the file is well formed.</param>
/// <param name="Reason">The key of the <c>SPO0097_Reason…</c> message; empty when the file is well formed.</param>
internal sealed record RegistryRead(IdRegistry? Registry, int Offset, string Reason)
{
    /// <summary>A file that follows the fixed shape.</summary>
    public static RegistryRead Parsed(IdRegistry registry) => new(registry, 0, string.Empty);

    /// <summary>A file that does not: the offset and the reason key of the first violation.</summary>
    public static RegistryRead Malformed(int offset, string reason) => new(null, offset, reason);

    /// <summary>Whether the file is malformed and must be reported to the developer.</summary>
    public bool IsMalformed => Registry is null;
}

/// <summary>
/// Reads the registry file (card P1.F2c-2.1a). One fixed shape, parsed by this small reader because the analyzer takes no JSON
/// package (D-102): <c>{"version":1,"records":[ … ]}</c>, each record an object of known keys. Keys may come in any order and
/// whitespace anywhere, so a hand edit still reads; anything else is the first violation, with its offset, and stops the read,
/// never a crash. The reason is a key, resolved into the developer's language where the diagnostic is reported.
/// </summary>
internal static class IdRegistryReader
{
    private const string Header = "{\"version\":1,\"records\":[";

    /// <summary>The registry, or the offset and the reason key of the first thing that is not the fixed shape.</summary>
    public static RegistryRead Read(string text)
    {
        var cursor = new Cursor(text);
        if (!cursor.Literal(Header))
            return RegistryRead.Malformed(cursor.At, "Header");
        var records = ImmutableArray.CreateBuilder<IdRecord>();
        while (true)
        {
            cursor.Skip();
            if (cursor.Done)
                return RegistryRead.Malformed(cursor.At, "Closed");
            if (cursor.Text[cursor.At] == ']')
                break;
            var record = Record(cursor);
            if (record is null)
                return RegistryRead.Malformed(cursor.At, cursor.Reason ?? "Record");
            records.Add(record);
            cursor.Skip();
            if (cursor.Done)
                return RegistryRead.Malformed(cursor.At, "Closed");
            if (cursor.Text[cursor.At] != ',' && cursor.Text[cursor.At] != ']')
                return RegistryRead.Malformed(cursor.At, "Separator");
            if (cursor.Text[cursor.At] == ',')
                cursor.At++;
        }
        cursor.At++;
        if (!cursor.Literal("}"))
            return RegistryRead.Malformed(cursor.At, "Closed");
        cursor.Skip();
        return cursor.Done ? RegistryRead.Parsed(new IdRegistry(new EquatableArray<IdRecord>(records.ToImmutable())))
            : RegistryRead.Malformed(cursor.At, "Trailing");
    }

    // One record: an object of the keys of its kind, in any order. The reason names the first rule the record breaks.
    private static IdRecord? Record(Cursor cursor)
    {
        // The first failure wins, so the offset stays where the read stopped and the reason names what went wrong there.
        IdRecord? Stop(string reason)
        {
            cursor.Fail(reason);
            return null;
        }

        // A day in the exact 'yyyy-MM-dd' form; the empty string is the null of the two optional dates.
        static bool Day(string day) =>
            day.Length == 0 || DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

        if (!cursor.Literal("{"))
            return Stop("Record");
        string? kind = null, id = null, cls = null, assembly = null, owner = null, root = null, rootAssembly = null, name = null, created = null, retired = null;
        string? tableSchema = null, tableName = null;
        IdRecordStatus? status = null;
        int? number = null;
        var seen = new HashSet<string>();
        while (true)
        {
            cursor.Skip();
            if (cursor.Done)
                return Stop("Closed");
            if (cursor.Text[cursor.At] == '}')
            {
                cursor.At++;
                break;
            }
            if (cursor.Text[cursor.At] == ',')
            {
                cursor.At++;
                continue;
            }
            var key = cursor.String("Record");
            if (key is null)
                return null;
            if (!seen.Add(key))
                return Stop("Key");
            cursor.Skip();
            if (!cursor.Literal(":"))
                return Stop("Record");
            cursor.Skip();
            switch (key)
            {
                case "kind":
                {
                    if (cursor.String("Value") is not { } read)
                        return null;
                    kind = read;
                    break;
                }
                case "id":
                {
                    if (cursor.String("Value") is not { } read)
                        return null;
                    id = read;
                    break;
                }
                case "class":
                {
                    if (cursor.String("Value") is not { } read)
                        return null;
                    cls = read;
                    break;
                }
                case "assembly":
                {
                    if (cursor.String("Value") is not { } read)
                        return null;
                    assembly = read;
                    break;
                }
                case "tableSchema":
                case "tableName":
                {
                    if (cursor.String("Value") is not { } read)
                        return null;
                    if (key == "tableSchema")
                        tableSchema = read;
                    else
                        tableName = read;
                    break;
                }
                case "owner":
                {
                    if (cursor.String("Value") is not { } read)
                        return null;
                    owner = read;
                    break;
                }
                case "root":
                {
                    if (cursor.String("Value") is not { } read)
                        return null;
                    root = read;
                    break;
                }
                case "rootAssembly":
                {
                    if (cursor.String("Value") is not { } read)
                        return null;
                    if (read.Length == 0)
                        return Stop("Value");
                    rootAssembly = read;
                    break;
                }
                case "name":
                {
                    if (cursor.String("Value") is not { } read)
                        return null;
                    name = read;
                    break;
                }
                case "number":
                {
                    // A field number: plain digits, no sign, 1 or more.
                    var end = cursor.At;
                    while (end < cursor.Text.Length && cursor.Text[end] is >= '0' and <= '9')
                        end++;
                    if (end == cursor.At || !int.TryParse(cursor.Text.Substring(cursor.At, end - cursor.At), NumberStyles.None, CultureInfo.InvariantCulture, out var read) || read < 1)
                        return Stop("Number");
                    number = read;
                    cursor.At = end;
                    break;
                }
                case "status":
                {
                    var value = cursor.String("Value");
                    if (value is null)
                        return null;
                    status = value switch { "active" => IdRecordStatus.Active, "retired" => IdRecordStatus.Retired, _ => null };
                    if (status is null)
                        return Stop("Status");
                    break;
                }
                case "created":
                case "retired":
                {
                    // The two dates may be null; the empty string stands for it, so a null still means the read failed.
                    var day = cursor.Literal("null") ? "" : cursor.String("Value");
                    if (day is null)
                        return null;
                    if (!Day(day))
                        return Stop("Date");
                    if (key == "created")
                        created = day.Length == 0 ? null : day;
                    else
                        retired = day.Length == 0 ? null : day;
                    break;
                }
                default:
                    return Stop("Key");
            }
        }
        if (kind != "entity" && kind != "field")
            return Stop("Kind");
        if (kind == "entity")
        {
            if (id is null || cls is null || assembly is null || status is null)
                return Stop("Missing");
            // A shared base class without an entity id of its own is keyed 'clr:' + its full name (card P1.F2c-2.1a).
            if (!Guid.TryParse(id, out _) && (!id.StartsWith("clr:", StringComparison.Ordinal) || id.Length == 4))
                return Stop("Id");
            if ((tableSchema is null) != (tableName is null))
                return Stop("Missing");
            if (tableName is not null && (tableName.Length == 0 || !Guid.TryParse(id, out _)))
                return Stop("Value");
            return new EntityIdRecord(id, cls, assembly, status.Value, created, tableSchema, tableName);
        }
        if (tableSchema is not null || tableName is not null)
            return Stop("Record");
        if (owner is null || root is null || name is null || number is null || status is null)
            return Stop("Missing");
        return new FieldIdRecord(owner, root, number.Value, name, status.Value, retired, rootAssembly);
    }

    private sealed class Cursor
    {
        public Cursor(string text) => Text = text;

        public string Text { get; }

        public int At { get; set; }

        public string? Reason { get; private set; }

        public bool Done => At >= Text.Length;

        /// <summary>The first failure wins, so the offset stays where the read stopped; later reasons change nothing.</summary>
        public bool Fail(string reason)
        {
            Reason ??= reason;
            return false;
        }

        public void Skip()
        {
            while (!Done && Text[At] is ' ' or '\t' or '\r' or '\n')
                At++;
        }

        /// <summary>A literal of the shape. Whitespace before it is skipped; on a mismatch the offset moves to the character that differs.</summary>
        public bool Literal(string literal)
        {
            Skip();
            for (var at = 0; at < literal.Length; at++)
            {
                if (At + at >= Text.Length || Text[At + at] != literal[at])
                {
                    At += at;
                    return false;
                }
            }
            At += literal.Length;
            return true;
        }

        /// <summary>A JSON string with the usual escapes; <paramref name="missing"/> names the rule broken when there is no string here.</summary>
        public string? String(string missing)
        {
            Skip();
            if (Done || Text[At] != '"')
            {
                Fail(missing);
                return null;
            }
            var at = At + 1;
            var builder = new System.Text.StringBuilder();
            while (true)
            {
                if (at >= Text.Length)
                {
                    Fail("String");
                    return null;
                }
                var character = Text[at++];
                if (character == '"')
                {
                    At = at;
                    return builder.ToString();
                }
                if (character != '\\')
                {
                    builder.Append(character);
                    continue;
                }
                if (at >= Text.Length)
                {
                    Fail("String");
                    return null;
                }
                character = Text[at++];
                switch (character)
                {
                    case '"': builder.Append('"'); break;
                    case '\\': builder.Append('\\'); break;
                    case '/': builder.Append('/'); break;
                    case 'b': builder.Append('\b'); break;
                    case 'f': builder.Append('\f'); break;
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case 't': builder.Append('\t'); break;
                    case 'u':
                        if (at + 4 > Text.Length || !ushort.TryParse(Text.Substring(at, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                        {
                            Fail("String");
                            return null;
                        }
                        builder.Append((char)code);
                        at += 4;
                        break;
                    default:
                        Fail("String");
                        return null;
                }
            }
        }
    }
}
