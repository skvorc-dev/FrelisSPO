using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.Migrations;

/// <summary>Turns a baseline snapshot into the tables an existing database must contain (D-68, MG-12).</summary>
/// <remarks>
/// Only what <c>CheckOnly</c> compares: table and column names (with the application prefix), types, nullability and the primary key.
/// A snapshot in tenant or company mode (D-88, D-156, card P1.F10.21) describes its tables without the hidden columns; they follow from
/// its flags in the shape <see cref="Schema.SchemaBuilder"/> gives a created schema: the tenant column first, the company column of a
/// company-owned table (and of a link between two of them) behind it, both non-null Guids, and the primary key ([tenant,] key).
/// </remarks>
internal static class BaselineSchema
{
    /// <param name="json">The baseline snapshot.</param>
    /// <param name="tablePrefix">The application table prefix, or null.</param>
    /// <param name="hidden">The names and Guid format of the hidden columns as the model names them; read only when the snapshot is in a mode.</param>
    /// <exception cref="FormatException">The snapshot is not valid canonical JSON or names a type or format that does not exist.</exception>
    public static (IReadOnlyList<SchemaTable> Tables, string Hash) Read(string json, string? tablePrefix, Func<(string Tenant, string Company, SpoGuidFormat Format)>? hidden = null)
    {
        StreamSnapshot snapshot;
        try
        {
            snapshot = StreamSnapshotCodec.Read(System.Text.Encoding.UTF8.GetBytes(json));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new FormatException("The baseline snapshot is not valid.", ex);
        }

        var modes = snapshot.TenantMode || snapshot.CompanyMode
            ? hidden?.Invoke() ?? throw new FormatException("The baseline snapshot is in a mode the model cannot name.")
            : default;
        // The hidden columns that lead a table: the tenant column in tenant mode, then the company column of a company-owned table.
        SchemaColumn[] Lead(bool companyOwned) =>
        [
            .. snapshot.TenantMode ? [new SchemaColumn(modes.Tenant, SpoStorageType.Guid, false, modes.Format)] : Array.Empty<SchemaColumn>(),
            .. snapshot.CompanyMode && companyOwned ? [new SchemaColumn(modes.Company, SpoStorageType.Guid, false, modes.Format)] : Array.Empty<SchemaColumn>(),
        ];
        // The provider reads these for what depends on the mode: on SQL Server the length of an undeclared indexed text column (442 or 434, not 450).
        var tenantName = snapshot.TenantMode ? modes.Tenant : null;
        var companyName = snapshot.CompanyMode ? modes.Company : null;
        string[] KeyLead() => snapshot.TenantMode ? [modes.Tenant] : [];

        var tables = new List<SchemaTable>();
        foreach (var entity in snapshot.Entities)
        {
            var name = QualifiedName.Prefixed(tablePrefix, entity.Table);
            // D-135: the key column of a baseline with a generated key is checked as generated.
            var columns = entity.Fields.Select(f => ToColumn(f) with { IsGenerated = entity.KeyGenerated && entity.PrimaryKey.Contains(f.Number) }).ToArray();
            var key = entity.PrimaryKey.Select(number => entity.Fields.First(f => f.Number == number).Column);
            // D-156: the company column is not part of the primary key, so a key is unique in its tenant whatever its company.
            tables.Add(new SchemaTable(name, [.. Lead(entity.CompanyOwned), .. columns], [.. KeyLead(), .. key]) { TenantColumn = tenantName, CompanyColumn = entity.CompanyOwned ? companyName : null, CompanyMode = snapshot.CompanyMode });
        }
        // A link table: one column per end, typed like that entity's key (D-83).
        foreach (var link in snapshot.Links)
        {
            var columns = new[] { (link.First, link.FirstColumn), (link.Second, link.SecondColumn) }.Select(end =>
            {
                var entity = snapshot.Entities.FirstOrDefault(e => e.Id == end.Item1) ?? throw new FormatException("The baseline snapshot links an entity it does not hold.");
                var key = entity.Fields.FirstOrDefault(f => entity.PrimaryKey.Count == 1 && f.Number == entity.PrimaryKey[0])
                    ?? throw new FormatException("The baseline snapshot links an entity without a one-column key.");
                return ToColumn(key) with { Name = end.Item2, IsNullable = false };
            }).ToArray();
            // D-156: a link between two company-owned classes has one company column, which leads its key behind the tenant column.
            var linkCompany = snapshot.Entities.First(e => e.Id == link.First).CompanyOwned;
            var lead = Lead(linkCompany);
            tables.Add(new SchemaTable(QualifiedName.Prefixed(tablePrefix, link.Table), [.. lead, .. columns], [.. lead.Select(static c => c.Name), link.FirstColumn, link.SecondColumn])
            {
                TenantColumn = tenantName, CompanyColumn = linkCompany ? companyName : null, CompanyMode = snapshot.CompanyMode, IsGeneratedLinkTable = true,
            });
        }
        return (tables, StreamSnapshotCodec.Hash(snapshot));
    }

    private static SchemaColumn ToColumn(FieldSnapshot field)
    {
        if (!Enum.TryParse(field.StorageType, out SpoStorageType type) || !Enum.IsDefined(type))
            throw new FormatException("The baseline snapshot names an unknown storage type.");
        var column = new SchemaColumn(field.Column, type, field.Nullable) { Precision = field.Precision, Scale = field.Scale, MaxLength = field.MaxLength,
            Collation = field.Collation, CollationIgnoresCase = field.Collation is not null && field.CollationIgnoresCase,
            AcceptsExistingType = (!BaseFieldNumbers.IsSystem(field.Number) || field.Number == BaseFieldNumbers.Id)
                && field.Format is not (nameof(SpoEnumFormat.TextCamelCase) or nameof(SpoEnumFormat.TextPascalCase)) };
        var format = field.Format;
        if (format is null)
            return column;
        if (format is nameof(SpoEnumFormat.TextCamelCase) or nameof(SpoEnumFormat.TextPascalCase))
            return column with { EnumFormat = Enum.Parse<SpoEnumFormat>(format), EnumMembers = field.EnumMembers };
        return type switch
        {
            SpoStorageType.Guid when Enum.TryParse(format, out SpoGuidFormat f) && Enum.IsDefined(f) => column with { GuidFormat = f },
            SpoStorageType.DateTime when Enum.TryParse(format, out SpoDateTimeFormat f) && Enum.IsDefined(f) => column with { DateTimeFormat = f },
            SpoStorageType.DateTimeOffset when Enum.TryParse(format, out SpoDateTimeOffsetFormat f) && Enum.IsDefined(f) => column with { DateTimeOffsetFormat = f },
            SpoStorageType.Decimal when Enum.TryParse(format, out SpoDecimalFormat f) && Enum.IsDefined(f) => column with { DecimalFormat = f },
            _ => throw new FormatException("The baseline snapshot names an unknown storage format."),
        };
    }
}
