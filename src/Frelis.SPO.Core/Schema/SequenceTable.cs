using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Schema;

/// <summary>The counter table of the sequential numbers (D-87, card P1.F8.2b): one row per series with its next number.</summary>
/// <remarks>
/// <para>A system table: it belongs to no entity, has the application's table prefix like the migration history table, and is
/// part of the schema only when the model has a sequential property. The stream <see cref="Stream"/>, which FrankenSPO owns,
/// creates it; the application writes no migration for it.</para>
/// <para>Columns: the entity's id (so a renamed class keeps its counters), the field number of the sequential property, the
/// series key (<see cref="SeriesKey"/>) and the next number. The first three are the primary key; in tenant mode the tenant column,
/// in company mode the company column behind it, lead the key.</para>
/// </remarks>
internal static class SequenceTable
{
    /// <summary>The table name after the application prefix.</summary>
    public const string Name = SpoMigrationBuilder.SequenceTableName;

    /// <summary>The migration stream FrankenSPO owns for its system tables. Its migrations are built in, never registered by an application.</summary>
    public const string Stream = "frankenspo";

    public const string EntityId = SpoMigrationBuilder.SequenceEntityIdColumn;
    public const string FieldNumber = SpoMigrationBuilder.SequenceFieldNumberColumn;
    public const string Key = "series_key";
    public const string NextValue = "next_value";

    /// <summary>The table as the schema model has it, with the application prefix.</summary>
    /// <param name="tablePrefix">The application table prefix, or null.</param>
    /// <param name="formats">The storage formats of the model.</param>
    /// <param name="tenantColumn">In tenant mode (D-88, P1.F10.3a) the hidden tenant column: it comes first and leads the key, so
    /// every tenant has its own series, and the series key is at most <see cref="SeriesKey.TenantMaxLength"/>. Null without tenant mode.</param>
    /// <param name="companyColumn">In company mode (D-157 (4), card P1.F10.5a-3) the hidden company column: it follows the tenant column and
    /// leads the key behind it, so every company has its own series; a class that is not company-owned has the empty company. The series key
    /// is then at most <see cref="SeriesKey.MaxLengthFor"/>. Null without company mode.</param>
    public static SchemaTable Table(string? tablePrefix, SpoStorageFormats formats, string? tenantColumn = null, string? companyColumn = null)
    {
        SchemaColumn[] columns =
        [
            new SchemaColumn(EntityId, SpoStorageType.Guid, false, formats.Guid),
            new SchemaColumn(FieldNumber, SpoStorageType.Int32, false),
            new SchemaColumn(Key, SpoStorageType.String, false) { MaxLength = SeriesKey.MaxLengthFor(tenantColumn is not null, companyColumn is not null) },
            new SchemaColumn(NextValue, SpoStorageType.Int64, false),
        ];
        string[] key = [EntityId, FieldNumber, Key];
        if (tenantColumn is null && companyColumn is null)
            return new SchemaTable((tablePrefix ?? string.Empty) + Name, columns, key);
        var hidden = new List<string>(2);
        var hiddenColumns = new List<SchemaColumn>(2);
        foreach (var name in new[] { tenantColumn, companyColumn })
        {
            if (name is null)
                continue;
            hidden.Add(name);
            hiddenColumns.Add(new SchemaColumn(name, SpoStorageType.Guid, false, formats.Guid));
        }
        return new SchemaTable((tablePrefix ?? string.Empty) + Name, [.. hiddenColumns, .. columns], [.. hidden, .. key])
        {
            TenantColumn = tenantColumn,
            CompanyColumn = companyColumn,
        };
    }

    /// <summary>The built-in migration that creates the table: version 1 of <see cref="Stream"/>. Its names carry no application prefix (D-56).</summary>
    public static SpoMigrationRegistration Migration(SpoStorageFormats formats) =>
        new(Stream, 1, "CreateSequenceTable", new Create(formats.Guid), null, false);

    private sealed class Create(SpoGuidFormat guidFormat) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => m.CreateTable(Name,
            [
                new SpoMigrationColumn(EntityId, SpoStorageType.Guid, false) { Format = guidFormat.ToString() },
                new SpoMigrationColumn(FieldNumber, SpoStorageType.Int32, false),
                new SpoMigrationColumn(Key, SpoStorageType.String, false) { MaxLength = SeriesKey.MaxLength },
                new SpoMigrationColumn(NextValue, SpoStorageType.Int64, false),
            ],
            [EntityId, FieldNumber, Key]);
    }
}
