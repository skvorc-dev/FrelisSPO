using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Schema;

/// <summary>The column of each property, shared by the schema and the ObjectSpace so both always agree (D-48, D-52).</summary>
internal static class PropertyColumns
{
    /// <summary>The column of <paramref name="property"/> in the table of <paramref name="entity"/>, before it is checked as an identifier.</summary>
    /// <remarks>
    /// A base column (found by field number, D-52) takes the entity's own name, else the model's, else the convention. Every other
    /// property takes its <c>[SpoColumn]</c> name, else the convention.
    /// </remarks>
    public static string Of(PropertyMetadata property, EntityMetadata entity, SpoBaseObjectOptions model, SpoNamingConvention convention)
    {
        if (BaseColumnOf(property.Number) is not { } column)
            return NameConversion.ColumnNameOf(property, convention);
        if (property.Number == BaseFieldNumbers.IsDeleted && DeleteMarkerOf(entity, model) is { } marker)
            return marker;
        if (property.Number == BaseFieldNumbers.Version && LockCounterOf(entity, model) is { } counter)
            return counter;
        return EntityNameOf(entity.BaseObject, column)
            ?? (model.ColumnNames.TryGetValue(column, out var modelName) ? modelName : NameConversion.Apply(property.ClrName, convention));
    }

    /// <summary>
    /// The column of the legacy delete marker of an entity (D-135, card P1.F20.3a), or null for the standard soft delete: its own, else the
    /// model's when its soft delete is on. Null for a class without the soft-delete property. Pass the root of a hierarchy.
    /// </summary>
    public static string? DeleteMarkerOf(EntityMetadata entity, SpoBaseObjectOptions model) =>
        !entity.Properties.Any(static p => p.Number == BaseFieldNumbers.IsDeleted) ? null
        : entity.BaseObject?.SoftDeleteMarkerColumn
            ?? (entity.BaseObject?.SoftDelete ?? model.SoftDelete ? model.SoftDeleteMarker : null);

    /// <summary>
    /// The column of the legacy lock counter of an entity (D-135, card P1.F20.3b), or null for the standard version column: its own, else the
    /// model's when its versioning is on. Null for a class without the version property. Pass the root of a hierarchy.
    /// </summary>
    public static string? LockCounterOf(EntityMetadata entity, SpoBaseObjectOptions model) =>
        !entity.Properties.Any(static p => p.Number == BaseFieldNumbers.Version) ? null
        : entity.BaseObject?.LockCounterColumn
            ?? (entity.BaseObject?.Versioning ?? model.Versioning ? model.LockCounter : null);

    /// <summary>Whether the root class <paramref name="entity"/> has a legacy delete marker or lock counter (D-135, card P1.F20.4).</summary>
    public static bool IsLegacyMapped(EntityMetadata entity, SpoBaseObjectOptions model) =>
        DeleteMarkerOf(entity, model) is not null || LockCounterOf(entity, model) is not null;

    /// <summary>
    /// The columns of the members of a complex value type property (D-131, card P1.F2b.11), in member order, each with the number the migration
    /// snapshot identifies it by and its name before it is checked as an identifier: the property's column name, an underscore and the
    /// member's column name. Nothing for any other property.
    /// </summary>
    public static IEnumerable<(PropertyMetadata Member, int Number, string Column)> MembersOf(PropertyMetadata property, EntityMetadata entity, SpoBaseObjectOptions model,
        SpoNamingConvention convention)
    {
        if (property.ValueType is not { } valueType)
            yield break;
        var prefix = Of(property, entity, model, convention);
        foreach (var member in valueType.Members)
            yield return (member, ValueMemberNumbers.Of(property.Number, member.Number), prefix + "_" + NameConversion.ColumnNameOf(member, convention));
    }

    private static SpoBaseColumn? BaseColumnOf(int number) => number switch
    {
        BaseFieldNumbers.Id => SpoBaseColumn.Id,
        BaseFieldNumbers.CreatedAt => SpoBaseColumn.CreatedAt,
        BaseFieldNumbers.ModifiedAt => SpoBaseColumn.ModifiedAt,
        BaseFieldNumbers.IsDeleted => SpoBaseColumn.IsDeleted,
        BaseFieldNumbers.DeletedAt => SpoBaseColumn.DeletedAt,
        BaseFieldNumbers.Version => SpoBaseColumn.Version,
        BaseFieldNumbers.CreatedBy => SpoBaseColumn.CreatedBy,
        BaseFieldNumbers.ModifiedBy => SpoBaseColumn.ModifiedBy,
        BaseFieldNumbers.DeletedBy => SpoBaseColumn.DeletedBy,
        BaseFieldNumbers.CreatedById => SpoBaseColumn.CreatedById,
        BaseFieldNumbers.ModifiedById => SpoBaseColumn.ModifiedById,
        BaseFieldNumbers.DeletedById => SpoBaseColumn.DeletedById,
        _ => null,
    };

    private static string? EntityNameOf(SpoBaseObjectSettings? settings, SpoBaseColumn column) => settings is not { } own ? null : column switch
    {
        SpoBaseColumn.Id => own.IdColumn,
        SpoBaseColumn.CreatedAt => own.CreatedAtColumn,
        SpoBaseColumn.ModifiedAt => own.ModifiedAtColumn,
        SpoBaseColumn.IsDeleted => own.IsDeletedColumn,
        SpoBaseColumn.DeletedAt => own.DeletedAtColumn,
        SpoBaseColumn.Version => own.VersionColumn,
        _ => null, // the "by" columns have no per-entity name yet; the model's name or the convention applies
    };
}
