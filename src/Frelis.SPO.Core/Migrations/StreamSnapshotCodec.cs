using System.Security.Cryptography;
using System.Text.Json;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Core.Migrations;

/// <summary>Writes a stream snapshot as canonical JSON, reads it back, and hashes it (D-68, MG-02).</summary>
/// <remarks>
/// Canonical means one byte sequence per snapshot: no whitespace or line breaks, keys in a fixed order, numbers in invariant form,
/// fields by field number, entities by ID, foreign and unique keys and indexes in a sorted order. Declared order is kept where it has a meaning:
/// the order of a primary key, of a foreign key's fields and of a unique key's fields. The hash is SHA-256 of these bytes, lower-case hex.
/// </remarks>
internal static class StreamSnapshotCodec
{
    /// <summary>The version of the canonical form; a reader rejects any other.</summary>
    public const int FormatVersion = 1;

    /// <summary>Writes the canonical JSON of <paramref name="snapshot"/>.</summary>
    public static byte[] Write(StreamSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("formatVersion", FormatVersion);
            writer.WriteString("stream", snapshot.Stream);
            writer.WriteStartArray("entities");
            foreach (var entity in snapshot.Entities.OrderBy(e => Key(e.Id), StringComparer.Ordinal))
                WriteEntity(writer, entity);
            writer.WriteEndArray();
            // Written only when there is one, so the snapshot (and its hash) of a model without many-to-many is what it was before (D-83).
            if (snapshot.Links.Count > 0)
            {
                writer.WriteStartArray("links");
                foreach (var link in snapshot.Links.OrderBy(l => l.Association, StringComparer.Ordinal))
                {
                    writer.WriteStartObject();
                    writer.WriteString("association", link.Association);
                    writer.WriteString("table", link.Table);
                    writer.WriteString("first", Key(link.First));
                    writer.WriteString("firstColumn", link.FirstColumn);
                    writer.WriteString("second", Key(link.Second));
                    writer.WriteString("secondColumn", link.SecondColumn);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            }
            // Written only when on, so the snapshot (and its hash) of a model without tenant mode is what it was before (D-88, P1.F10.3a).
            if (snapshot.TenantMode)
                writer.WriteBoolean("tenantMode", true);
            // Written only when on, like the tenant mode (D-157, card P1.F10.5b).
            if (snapshot.CompanyMode)
                writer.WriteBoolean("companyMode", true);
            // Written only when there is at least one view, so snapshots of models without views stay unchanged (card P1.F19.5a).
            if (snapshot.Views.Count > 0)
            {
                writer.WriteStartArray("views");
                foreach (var view in snapshot.Views.OrderBy(v => Key(v.Id), StringComparer.Ordinal))
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", Key(view.Id));
                    writer.WriteString("name", view.Name);
                    writer.WriteString("hash", view.DefinitionHash);
                    writer.WriteStartArray("columns");
                    foreach (var col in view.Columns)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("name", col.Name);
                        writer.WriteString("type", col.StorageType);
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                    if (view.SourceTables.Count > 0)
                    {
                        writer.WriteStartArray("sources");
                        foreach (var src in view.SourceTables.OrderBy(static s => s, StringComparer.Ordinal))
                            writer.WriteStringValue(src);
                        writer.WriteEndArray();
                    }
                    if (view.DependsOn.Count > 0)
                    {
                        writer.WriteStartArray("dependsOn");
                        foreach (var dep in view.DependsOn.OrderBy(static d => d, StringComparer.Ordinal))
                            writer.WriteStringValue(dep);
                        writer.WriteEndArray();
                    }
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            }
            writer.WriteEndObject();
        }
        return buffer.ToArray();
    }

    /// <summary>The lower-case hex SHA-256 of the canonical JSON of <paramref name="snapshot"/>.</summary>
    public static string Hash(StreamSnapshot snapshot) => Convert.ToHexStringLower(SHA256.HashData(Write(snapshot)));

    /// <summary>Reads canonical JSON written by <see cref="Write"/>. Unknown or missing properties and another format version are rejected.</summary>
    /// <exception cref="InvalidDataException">The JSON is not a snapshot of this format.</exception>
    public static StreamSnapshot Read(ReadOnlyMemory<byte> json)
    {
        using var document = JsonDocument.Parse(json);
        var root = Object(document.RootElement, "formatVersion", "stream", "entities", "?links", "?tenantMode", "?companyMode", "?views");
        if (Int(root["formatVersion"]) != FormatVersion)
            throw new InvalidDataException($"Unsupported snapshot format version; this reader understands {FormatVersion}.");
        var entities = Array(root["entities"]).Select(ReadEntity).ToArray();
        var links = root.TryGetValue("links", out var list) ? Array(list).Select(ReadLink).ToArray() : null;
        var views = root.TryGetValue("views", out var viewList) ? Array(viewList).Select(ReadView).ToArray() : [];
        // Written only as true; any other value is not of this format.
        if (root.TryGetValue("tenantMode", out var tenantMode) && tenantMode.ValueKind != JsonValueKind.True)
            throw new InvalidDataException("The tenant mode of a snapshot is written only as true.");
        if (root.TryGetValue("companyMode", out var companyMode) && companyMode.ValueKind != JsonValueKind.True)
            throw new InvalidDataException("The company mode of a snapshot is written only as true.");
        return new StreamSnapshot(String(root["stream"]), entities, links)
        {
            TenantMode = tenantMode.ValueKind == JsonValueKind.True,
            CompanyMode = companyMode.ValueKind == JsonValueKind.True,
            Views = views,
        };
    }

    private static ViewSnapshot ReadView(JsonElement element)
    {
        var view = Object(element, "id", "name", "hash", "columns", "?sources", "?dependsOn");
        var cols = Array(view["columns"]).Select(c =>
        {
            var col = Object(c, "name", "type");
            return new ViewColumnSnapshot(String(col["name"]), String(col["type"]));
        }).ToArray();
        var sources = view.TryGetValue("sources", out var srcArr) ? Array(srcArr).Select(String).ToArray() : [];
        var dependsOn = view.TryGetValue("dependsOn", out var depArr) ? Array(depArr).Select(String).ToArray() : [];
        return new ViewSnapshot(Guid.ParseExact(String(view["id"]), "D"), String(view["name"]), String(view["hash"]), cols, sources, dependsOn);
    }

    private static LinkSnapshot ReadLink(JsonElement element)
    {
        var link = Object(element, "association", "table", "first", "firstColumn", "second", "secondColumn");
        return new LinkSnapshot(
            String(link["association"]),
            String(link["table"]),
            Guid.ParseExact(String(link["first"]), "D"),
            String(link["firstColumn"]),
            Guid.ParseExact(String(link["second"]), "D"),
            String(link["secondColumn"]));
    }

    private static void WriteEntity(Utf8JsonWriter writer, EntitySnapshot entity)
    {
        writer.WriteStartObject();
        writer.WriteString("id", Key(entity.Id));
        writer.WriteString("table", entity.Table);
        writer.WriteStartArray("primaryKey");
        foreach (var number in entity.PrimaryKey)
            writer.WriteNumberValue(number);
        writer.WriteEndArray();

        writer.WriteStartArray("fields");
        foreach (var field in entity.Fields.OrderBy(f => f.Number))
            WriteField(writer, field);
        writer.WriteEndArray();

        writer.WriteStartArray("foreignKeys");
        foreach (var key in entity.ForeignKeys.OrderBy(k => k.Fields, Ints).ThenBy(k => Key(k.References), StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            WriteNumbers(writer, "fields", key.Fields);
            writer.WriteString("references", Key(key.References));
            WriteNumbers(writer, "referencedFields", key.ReferencedFields);
            if (!key.GenerateConstraint)
                writer.WriteBoolean("generateConstraint", false);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();

        writer.WriteStartArray("uniqueKeys");
        foreach (var key in entity.UniqueKeys.OrderBy(k => k, Ints))
        {
            writer.WriteStartArray();
            foreach (var number in key)
                writer.WriteNumberValue(number);
            writer.WriteEndArray();
        }
        writer.WriteEndArray();

        // Written only when there is one, so the snapshot (and its hash) of a model without references is what it was before (D-83).
        if (entity.Indexes.Count > 0)
        {
            writer.WriteStartArray("indexes");
            foreach (var index in entity.Indexes.OrderBy(k => k, Ints))
            {
                writer.WriteStartArray();
                foreach (var number in index)
                    writer.WriteNumberValue(number);
                writer.WriteEndArray();
            }
            writer.WriteEndArray();
        }

        // Written only when there is one, for the same reason (D-130). Sorted by fields, then uniqueness, then name.
        if (entity.IndexDefinitions.Count > 0)
        {
            writer.WriteStartArray("indexDefinitions");
            foreach (var index in entity.IndexDefinitions.OrderBy(k => k.Fields, Ints).ThenBy(k => k.Unique).ThenBy(k => k.Name, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                if (index.Name is not null)
                    writer.WriteString("name", index.Name);
                WriteNumbers(writer, "fields", index.Fields);
                writer.WriteBoolean("unique", index.Unique);
                if (index.Condition.Count > 0)
                {
                    // The order of the terms is kept: it is the order the index was created with.
                    writer.WriteStartArray("where");
                    foreach (var term in index.Condition)
                    {
                        writer.WriteStartObject();
                        writer.WriteNumber("field", term.Field);
                        writer.WriteString("operator", term.Operator);
                        if (term.Value is bool flag)
                            writer.WriteBoolean("value", flag);
                        else if (term.Value is long number)
                            writer.WriteNumber("value", number);
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }

        // Written only when there is one, for the same reason (D-87). Sorted by the number's field.
        if (entity.Sequentials.Count > 0)
        {
            writer.WriteStartArray("sequentials");
            foreach (var sequential in entity.Sequentials.OrderBy(k => k.Number))
            {
                writer.WriteStartObject();
                writer.WriteNumber("number", sequential.Number);
                // The order of the series fields is kept: it is the order of the index and of the series key.
                WriteNumbers(writer, "seriesBy", sequential.SeriesFields);
                writer.WriteString("index", sequential.Index);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }

        // Written only when true, so the snapshot (and its hash) of a model without company mode is what it was before (D-156, P1.F10.5a-1).
        if (entity.CompanyOwned)
            writer.WriteBoolean("companyOwned", true);
        // Written only when true, for the same reason (D-135, card P1.F20.1).
        if (entity.KeyGenerated)
            writer.WriteBoolean("keyGenerated", true);
        writer.WriteEndObject();
    }

    private static void WriteField(Utf8JsonWriter writer, FieldSnapshot field)
    {
        writer.WriteStartObject();
        writer.WriteNumber("number", field.Number);
        writer.WriteString("column", field.Column);
        writer.WriteString("type", field.StorageType);
        writer.WriteBoolean("nullable", field.Nullable);
        if (field.Format is not null)
            writer.WriteString("format", field.Format);
        if (field.Precision is { } precision)
            writer.WriteNumber("precision", precision);
        if (field.Scale is { } scale)
            writer.WriteNumber("scale", scale);
        // Written only when declared, so the snapshot (and its hash) of a model without a declared length is what it was (D-130).
        if (field.MaxLength is { } maxLength)
            writer.WriteNumber("maxLength", maxLength);
        // Written only when declared, so the snapshot (and its hash) of a model without a collation is what it was (D-154).
        if (field.Collation is { } collation)
        {
            writer.WriteString("collation", collation);
            if (field.CollationIgnoresCase)
                writer.WriteBoolean("collationIgnoresCase", true);
        }
        if (field.ColumnDefault is { } declared)
        {
            writer.WriteStartObject("columnDefault");
            if (declared.Sqlite is { } sqlite) writer.WriteString("sqlite", sqlite);
            if (declared.PostgreSql is { } postgres) writer.WriteString("postgresql", postgres);
            if (declared.SqlServer is { } server) writer.WriteString("sqlserver", server);
            writer.WriteEndObject();
        }
        if (field.EnumMembers is { } members)
        {
            writer.WriteStartArray("enumMembers");
            foreach (var member in members.OrderBy(m => m.Value).ThenBy(m => m.Name, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("name", member.Name);
                writer.WriteNumber("value", member.Value);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        writer.WriteEndObject();
    }

    private static void WriteNumbers(Utf8JsonWriter writer, string name, IReadOnlyList<int> numbers)
    {
        writer.WriteStartArray(name);
        foreach (var number in numbers)
            writer.WriteNumberValue(number);
        writer.WriteEndArray();
    }

    private static EntitySnapshot ReadEntity(JsonElement element)
    {
        var entity = Object(element, "id", "table", "primaryKey", "fields", "foreignKeys", "uniqueKeys", "?indexes", "?indexDefinitions", "?sequentials", "?companyOwned", "?keyGenerated");
        if (entity.TryGetValue("companyOwned", out var companyOwned) && companyOwned.ValueKind != JsonValueKind.True)
            throw new InvalidDataException("The company ownership of an entity is written only as true.");
        if (entity.TryGetValue("keyGenerated", out var keyGenerated) && keyGenerated.ValueKind != JsonValueKind.True)
            throw new InvalidDataException("The generated key of an entity is written only as true.");
        return new EntitySnapshot(
            Guid.ParseExact(String(entity["id"]), "D"),
            String(entity["table"]),
            Array(entity["primaryKey"]).Select(Int),
            Array(entity["fields"]).Select(ReadField),
            Array(entity["foreignKeys"]).Select(ReadForeignKey),
            Array(entity["uniqueKeys"]).Select(key => Array(key).Select(Int)),
            entity.TryGetValue("indexes", out var indexes) ? Array(indexes).Select(index => Array(index).Select(Int)) : null,
            entity.TryGetValue("indexDefinitions", out var definitions) ? Array(definitions).Select(ReadIndex).ToArray() : null)
        {
            Sequentials = entity.TryGetValue("sequentials", out var sequentials) ? Array(sequentials).Select(ReadSequential).ToArray() : [],
            CompanyOwned = companyOwned.ValueKind == JsonValueKind.True,
            KeyGenerated = keyGenerated.ValueKind == JsonValueKind.True,
        };
    }

    private static SequentialSnapshot ReadSequential(JsonElement element)
    {
        var sequential = Object(element, "number", "seriesBy", "index");
        return new SequentialSnapshot(Int(sequential["number"]), Array(sequential["seriesBy"]).Select(Int).ToArray(), String(sequential["index"]));
    }

    private static IndexSnapshot ReadIndex(JsonElement element)
    {
        var index = Object(element, "?name", "fields", "unique", "?where");
        var terms = index.TryGetValue("where", out var where)
            ? Array(where).Select(t =>
            {
                var term = Object(t, "field", "operator", "?value");
                object? value = !term.TryGetValue("value", out var constant) ? null
                    : constant.ValueKind is JsonValueKind.True or JsonValueKind.False ? constant.GetBoolean() : Long(constant);
                return new IndexTermSnapshot(Int(term["field"]), String(term["operator"]), value);
            }).ToArray()
            : [];
        return new IndexSnapshot(index.TryGetValue("name", out var name) ? String(name) : null, Array(index["fields"]).Select(Int).ToArray(), Bool(index["unique"]), terms);
    }

    private static FieldSnapshot ReadField(JsonElement element)
    {
        var field = Object(element, "number", "column", "type", "nullable", "?format", "?precision", "?scale", "?maxLength", "?collation", "?collationIgnoresCase", "?enumMembers", "?columnDefault");
        var collation = field.TryGetValue("collation", out var collationName) ? String(collationName) : null;
        var ignoresCase = field.TryGetValue("collationIgnoresCase", out var caseFlag);
        if (ignoresCase && (caseFlag.ValueKind != JsonValueKind.True || collation is null))
            throw new InvalidDataException("The case flag of a collation is written only as true, and only with a collation.");
        var members = field.TryGetValue("enumMembers", out var list)
            ? Array(list).Select(m =>
            {
                var member = Object(m, "name", "value");
                return new SpoEnumMember(String(member["name"]), Long(member["value"]));
            }).ToArray()
            : null;
        return new FieldSnapshot(
            Int(field["number"]),
            String(field["column"]),
            String(field["type"]),
            Bool(field["nullable"]),
            field.TryGetValue("format", out var format) ? String(format) : null,
            field.TryGetValue("precision", out var precision) ? Int(precision) : null,
            field.TryGetValue("scale", out var scale) ? Int(scale) : null,
            members)
        {
            MaxLength = field.TryGetValue("maxLength", out var maxLength) ? Int(maxLength) : null,
            Collation = collation,
            CollationIgnoresCase = ignoresCase,
            ColumnDefault = field.TryGetValue("columnDefault", out var declared) ? ReadColumnDefault(declared) : null,
        };
    }

    private static SpoColumnDefaultExpressions ReadColumnDefault(JsonElement element)
    {
        var data = Object(element, "?sqlite", "?postgresql", "?sqlserver");
        if (data.Count == 0)
            throw new InvalidDataException("A column default has no provider expression.");
        string? Value(string provider) => data.TryGetValue(provider, out var expression) ? String(expression) : null;
        return new(Value("sqlite"), Value("postgresql"), Value("sqlserver"));
    }

    private static ForeignKeySnapshot ReadForeignKey(JsonElement element)
    {
        var key = Object(element, "fields", "references", "referencedFields", "?generateConstraint");
        var suppress = key.TryGetValue("generateConstraint", out var generateConstraint);
        if (suppress && generateConstraint.ValueKind != JsonValueKind.False)
            throw new InvalidDataException("A suppressed foreign key must declare generateConstraint as false.");
        return new ForeignKeySnapshot(
            Array(key["fields"]).Select(Int).ToArray(),
            Guid.ParseExact(String(key["references"]), "D"),
            Array(key["referencedFields"]).Select(Int).ToArray())
        {
            GenerateConstraint = !suppress,
        };
    }

    // The canonical text of an ID: lower-case, hyphenated.
    private static string Key(Guid id) => id.ToString("D");

    // Lists of numbers compare element by element, and a list that is a prefix of another sorts first.
    private static readonly IComparer<IEnumerable<int>> Ints = Comparer<IEnumerable<int>>.Create(CompareNumbers);

    private static int CompareNumbers(IEnumerable<int>? left, IEnumerable<int>? right)
    {
        using var a = (left ?? []).GetEnumerator();
        using var b = (right ?? []).GetEnumerator();
        while (true)
        {
            var hasA = a.MoveNext();
            var hasB = b.MoveNext();
            if (!hasA || !hasB)
                return hasA == hasB ? 0 : hasA ? 1 : -1;
            var order = a.Current.CompareTo(b.Current);
            if (order != 0)
                return order;
        }
    }

    // Reads an object whose properties are exactly the listed names; a name starting with '?' is optional.
    private static Dictionary<string, JsonElement> Object(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("A snapshot object was expected.");
        var allowed = names.Select(n => n.TrimStart('?')).ToHashSet(StringComparer.Ordinal);
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name))
                throw new InvalidDataException($"Unknown snapshot property '{property.Name}'.");
            result[property.Name] = property.Value;
        }
        foreach (var name in names.Where(n => !n.StartsWith('?')))
            if (!result.ContainsKey(name))
                throw new InvalidDataException($"Snapshot property '{name}' is missing.");
        return result;
    }

    private static IEnumerable<JsonElement> Array(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("A snapshot array was expected.");
        return element.EnumerateArray();
    }

    private static string String(JsonElement element) =>
        element.ValueKind == JsonValueKind.String ? element.GetString()! : throw new InvalidDataException("A snapshot string was expected.");

    private static bool Bool(JsonElement element) =>
        element.ValueKind is JsonValueKind.True or JsonValueKind.False ? element.GetBoolean() : throw new InvalidDataException("A snapshot boolean was expected.");

    private static int Int(JsonElement element) =>
        element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var value) ? value : throw new InvalidDataException("A snapshot integer was expected.");

    private static long Long(JsonElement element) =>
        element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var value) ? value : throw new InvalidDataException("A snapshot integer was expected.");
}
