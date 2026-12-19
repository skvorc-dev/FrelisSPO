using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Migrations;

namespace Frelis.SPO.Core.Migrations;

/// <summary>The checksum of a migration: SHA-256 of its canonical, provider-neutral operation list (D-68, MG-04).</summary>
/// <remarks>
/// The text names no provider and uses the invariant culture, so the same migration has the same checksum on every provider and
/// machine. Raw SQL text and parameter values are part of it, so editing an applied migration is detected. The checksum is of the
/// operations only, never of the stream, version or name.
/// </remarks>
internal static class MigrationChecksum
{
    public static string Compute(IReadOnlyList<SpoMigrationOperation> operations)
    {
        var text = new StringBuilder();
        foreach (var operation in operations)
            Write(text, operation);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static void Write(StringBuilder text, SpoMigrationOperation operation)
    {
        text.Append("op ").Append(operation.Kind).Append('\n');
        Field(text, "table", operation.Table);
        Field(text, "name", operation.Name);
        Field(text, "newName", operation.NewName);
        if (operation.Column is { } column)
            Column(text, "column", column);
        foreach (var c in operation.Columns)
            Column(text, "col", c);
        List(text, "key", operation.KeyColumns);
        foreach (var fk in operation.ForeignKeys)
        {
            List(text, "fk", fk.Columns);
            Field(text, "fkTable", fk.ReferencedTable);
            List(text, "fkRef", fk.ReferencedColumns);
        }
        foreach (var unique in operation.UniqueKeys)
            List(text, "unique", unique);
        // Written only when there is one, so the checksum of every migration without a condition is what it was.
        foreach (var term in operation.Condition?.Terms ?? [])
            text.Append("where ").Append(Quote(term.Column)).Append(' ').Append(term.Operator).Append(' ').Append(Value(term.Value)).Append('\n');
        if (operation.PreviousMaxLength is { } previous)
            text.Append("previousMax ").Append(previous.ToString(CultureInfo.InvariantCulture)).Append('\n');
        // Written only for the operation that has them, so the checksum of every other migration is what it was.
        if (operation.EntityId is { } entityId)
            text.Append("entity ").Append(Value(entityId)).Append('\n');
        if (operation.FieldNumber is { } fieldNumber)
            text.Append("field ").Append(Value(fieldNumber)).Append('\n');
        List(text, "tables", operation.Tables);
        if (operation.ExistingRowsTenant is { } tenant)
            text.Append("tenant ").Append(Value(tenant)).Append('\n');
        List(text, "links", operation.Links);
        foreach (var id in operation.EntityIds)
            text.Append("entityId ").Append(Value(id)).Append('\n');
        if (operation.ExistingRowsCompany is { } company)
            text.Append("company ").Append(Value(company)).Append('\n');
        Field(text, "provider", operation.Provider);
        Field(text, "sql", operation.Sql);
        // Parameters are written by name so the checksum does not depend on the dictionary's insertion order.
        foreach (var (name, value) in operation.Parameters.OrderBy(p => p.Key, StringComparer.Ordinal))
            Field(text, "param " + Quote(name), Value(value));
    }

    private static void Column(StringBuilder text, string label, SpoMigrationColumn column)
    {
        text.Append(label).Append(' ').Append(Quote(column.Name)).Append(' ').Append(column.StorageType)
            .Append(column.IsNullable ? " null" : " notnull")
            .Append(" format=").Append(column.Format is null ? "-" : Quote(column.Format))
            .Append(" precision=").Append(column.Precision?.ToString(CultureInfo.InvariantCulture) ?? "-")
            .Append(" scale=").Append(column.Scale?.ToString(CultureInfo.InvariantCulture) ?? "-")
            .Append(" default=").Append(Value(column.DefaultValue));
        // Written only when declared, so the checksum of every migration without a length is what it was.
        if (column.MaxLength is { } maxLength)
            text.Append(" max=").Append(maxLength.ToString(CultureInfo.InvariantCulture));
        if (column.IsGenerated)
            text.Append(" generated");
        if (column.ColumnDefault is { } declared)
            text.Append(" default-sql=").Append(Value(declared.Sqlite)).Append(' ')
                .Append(Value(declared.PostgreSql)).Append(' ').Append(Value(declared.SqlServer));
        // Likewise for a collation (D-154).
        if (column.Collation is { } collation)
            text.Append(" collate=").Append(Quote(collation)).Append(column.CollationIgnoresCase ? " ci" : "");
        text.Append('\n');
    }

    private static void List(StringBuilder text, string label, IReadOnlyList<string> names)
    {
        if (names.Count == 0)
            return;
        text.Append(label);
        foreach (var name in names)
            text.Append(' ').Append(Quote(name));
        text.Append('\n');
    }

    private static void Field(StringBuilder text, string label, string? value)
    {
        if (value is not null && value.Length > 0)
            text.Append(label).Append(' ').Append(Quote(value)).Append('\n');
    }

    // A tagged invariant text, so 1 (int), 1L and "1" differ and a value cannot be mistaken for another type.
    private static string Value(object? value) => value switch
    {
        null => "null",
        bool b => "bool:" + (b ? "true" : "false"),
        int i => "int:" + i.ToString(CultureInfo.InvariantCulture),
        long l => "long:" + l.ToString(CultureInfo.InvariantCulture),
        decimal d => "decimal:" + d.ToString(CultureInfo.InvariantCulture),
        double d => "double:" + d.ToString("R", CultureInfo.InvariantCulture),
        string s => "string:" + Quote(s),
        Guid g => "guid:" + g.ToString("D"),
        DateTime dt => "datetime:" + dt.Ticks.ToString(CultureInfo.InvariantCulture) + ":" + dt.Kind,
        DateTimeOffset o => "datetimeoffset:" + o.UtcTicks.ToString(CultureInfo.InvariantCulture) + ":" + o.Offset.Ticks.ToString(CultureInfo.InvariantCulture),
        DateOnly d => "dateonly:" + d.DayNumber.ToString(CultureInfo.InvariantCulture),
        TimeOnly t => "timeonly:" + t.Ticks.ToString(CultureInfo.InvariantCulture),
        byte[] bytes => "bytes:" + Convert.ToHexStringLower(bytes),
        _ => throw new ArgumentException("The value type is not supported in a migration.", nameof(value)),
    };

    // Quoted with escapes, so a value containing a newline or a quote cannot imitate the next line of the canonical text.
    private static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal) + "\"";
}
