using System.Globalization;
using System.Text;

namespace Frelis.SPO.Generators.Registry;

/// <summary>
/// Writes the registry file (card P1.F2c-2.1a): the one "regenerate" routine that turns records back into the canonical text.
/// One record per line, sorted by (kind, id or class, number) with a fixed key order, so two branches that only added records
/// merge cleanly and a second run over the same records writes byte-identical output.
/// </summary>
internal static class IdRegistryWriter
{
    /// <summary>The canonical text of the records: the header line, one record per line, the closing line, one trailing newline.</summary>
    public static string Write(IReadOnlyList<IdRecord> records)
    {
        var builder = new StringBuilder("{\"version\":1,\"records\":[");
        var first = true;
        // OrderBy is stable, so records the sort cannot tell apart keep the order they came in.
        foreach (var record in records.OrderBy(static record => record, Comparer<IdRecord>.Create(Compare)))
        {
            builder.Append(first ? '\n' : ",\n");
            first = false;
            Write(builder, record);
        }
        return builder.Append("\n]}\n").ToString();
    }

    /// <summary>
    /// The canonical order (card P1.F2c-2.1a): entities before fields; an entity by its id, a field by its owner and number,
    /// so a branch that adds a record next to another branch's writes the same file.
    /// </summary>
    public static int Compare(IdRecord left, IdRecord right)
    {
        if (left.Kind != right.Kind)
            return left.Kind == IdRecordKind.Entity ? -1 : 1;
        if (left is EntityIdRecord entity && right is EntityIdRecord other)
        {
            var byId = string.CompareOrdinal(entity.Id, other.Id);
            return byId != 0 ? byId : string.CompareOrdinal(entity.Class, other.Class);
        }
        // Safe: both records are fields here, because the kinds are equal.
        var field = (FieldIdRecord)left;
        var another = (FieldIdRecord)right;
        var byOwner = string.CompareOrdinal(field.Owner, another.Owner);
        if (byOwner != 0)
            return byOwner;
        var byNumber = field.Number.CompareTo(another.Number);
        if (byNumber != 0)
            return byNumber;
        var byName = string.CompareOrdinal(field.Name, another.Name);
        // A record of an older file has no root assembly and sorts first.
        return byName != 0 ? byName : string.CompareOrdinal(field.RootAssembly, another.RootAssembly);
    }

    private static void Write(StringBuilder builder, IdRecord record)
    {
        switch (record)
        {
            case EntityIdRecord entity:
                builder.Append("{\"kind\":\"entity\",\"id\":").Append(Text(entity.Id))
                    .Append(",\"class\":").Append(Text(entity.Class))
                    .Append(",\"assembly\":").Append(Text(entity.Assembly))
                    .Append(",\"status\":").Append(Status(entity.Status))
                    .Append(",\"created\":").Append(Day(entity.CreatedOn));
                if (entity.TableSchema is not null && entity.TableName is not null)
                    builder.Append(",\"tableSchema\":").Append(Text(entity.TableSchema))
                        .Append(",\"tableName\":").Append(Text(entity.TableName));
                builder.Append('}');
                break;
            case FieldIdRecord field:
                builder.Append("{\"kind\":\"field\",\"owner\":").Append(Text(field.Owner))
                    .Append(",\"root\":").Append(Text(field.Root))
                    .Append(field.RootAssembly is null ? "" : ",\"rootAssembly\":" + Text(field.RootAssembly))
                    .Append(",\"number\":").Append(field.Number.ToString(CultureInfo.InvariantCulture))
                    .Append(",\"name\":").Append(Text(field.Name))
                    .Append(",\"status\":").Append(Status(field.Status))
                    .Append(",\"retired\":").Append(Day(field.RetiredOn)).Append('}');
                break;
        }
    }

    private static string Status(IdRecordStatus status) => status == IdRecordStatus.Active ? "\"active\"" : "\"retired\"";

    private static string Day(string? day) => day is null ? "null" : Text(day);

    // A JSON string with the escapes the reader knows; the names of the shape need none of them.
    private static string Text(string value)
    {
        var builder = new StringBuilder("\"");
        foreach (var character in value)
            builder.Append(character switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\b' => "\\b",
                '\f' => "\\f",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                < ' ' => "\\u" + ((int)character).ToString("x4", CultureInfo.InvariantCulture),
                _ => character,
            });
        return builder.Append('"').ToString();
    }
}
