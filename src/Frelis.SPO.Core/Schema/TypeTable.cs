using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Schema;

/// <summary>The type table <c>spo_types</c> (D-84, card P1.F2b.3): one row per class of a model's hierarchies, so a person reading <c>spo_type</c> sees a name.</summary>
/// <remarks>
/// A system table like the counter table: it belongs to no entity, has the application's table prefix like the migration history table, and is
/// part of the schema only when the model has a hierarchy. The stream <see cref="Stream"/>, which FrankenSPO owns, creates it. Its rows are written
/// by <see cref="TypeTableSync"/>: upsert only, never deleted.
/// </remarks>
internal static class TypeTable
{
    /// <summary>The table name after the application prefix.</summary>
    public const string Name = "spo_types";

    /// <summary>The migration stream FrankenSPO owns for this table.</summary>
    public const string Stream = "frankenspo-types";

    public const string TypeId = "type_id";
    public const string TypeName = "name";
    public const string ClassName = "class";
    public const string RootName = "root";

    private const int NameLength = 256;
    private const int ClassLength = 512;

    /// <summary>The table as the schema model has it, with the application prefix.</summary>
    public static SchemaTable Table(string? tablePrefix, SpoStorageFormats formats) =>
        new((tablePrefix ?? string.Empty) + Name,
        [
            new SchemaColumn(TypeId, SpoStorageType.Guid, false, formats.Guid),
            new SchemaColumn(TypeName, SpoStorageType.String, false) { MaxLength = NameLength },
            new SchemaColumn(ClassName, SpoStorageType.String, false) { MaxLength = ClassLength },
            new SchemaColumn(RootName, SpoStorageType.String, false) { MaxLength = NameLength },
        ], [TypeId]);

    /// <summary>The built-in migration that creates the table: version 1 of <see cref="Stream"/>. Its names carry no application prefix (D-56).</summary>
    public static SpoMigrationRegistration Migration(SpoStorageFormats formats) =>
        new(Stream, 1, "CreateTypeTable", new Create(formats.Guid), null, false);

    /// <summary>The rows of the model: a class of a hierarchy, whether root or derived, with its readable name, full CLR name and root.</summary>
    public static IReadOnlyList<TypeRow> Rows(IReadOnlyList<EntityMetadata> entities)
    {
        var withDerived = entities.Where(static e => e.Hierarchy is not null).Select(static e => e.Hierarchy!.RootId)
            .Concat(entities.Where(static e => e.HasTypeColumnAlways).Select(static e => e.Id)).ToHashSet();
        var byId = entities.ToDictionary(static e => e.Id);
        var rows = new List<TypeRow>();
        foreach (var entity in entities)
        {
            if (entity.Hierarchy is null && !withDerived.Contains(entity.Id))
                continue;
            var root = entity.Hierarchy is { } hierarchy ? byId[hierarchy.RootId] : entity;
            if (root.LegacyTypeColumn is not null)
                continue; // card P1.F20.7: its classes have rows in the application's own type table
            rows.Add(new TypeRow(entity.Id.Value, entity.Hierarchy?.TypeName ?? entity.TypeName ?? Short(entity.ClrName), entity.ClrName, Short(root.ClrName)));
        }
        return rows;
    }

    private static string Short(string clrName) => clrName[(clrName.LastIndexOf('.') + 1)..];

    private sealed class Create(SpoGuidFormat guidFormat) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => m.CreateTable(Name,
            [
                new SpoMigrationColumn(TypeId, SpoStorageType.Guid, false) { Format = guidFormat.ToString() },
                new SpoMigrationColumn(TypeName, SpoStorageType.String, false) { MaxLength = NameLength },
                new SpoMigrationColumn(ClassName, SpoStorageType.String, false) { MaxLength = ClassLength },
                new SpoMigrationColumn(RootName, SpoStorageType.String, false) { MaxLength = NameLength },
            ],
            [TypeId]);
    }
}

/// <summary>One row of the type table.</summary>
internal sealed record TypeRow(Guid Id, string Name, string Class, string Root);
