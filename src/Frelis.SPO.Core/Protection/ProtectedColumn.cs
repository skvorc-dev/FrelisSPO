using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Core.Protection;

/// <summary>One protected column of an entity (D-93, card P1.F16.4): its property, its declaration and the field the codec names in errors.</summary>
/// <remarks>Built once per entity at activation. The path to the data subject is bound when the model is built, since it needs every class.</remarks>
internal sealed class ProtectedColumn
{
    /// <summary>A protected column.</summary>
    /// <param name="column">The index of the column in the entity's table.</param>
    /// <param name="property">The property behind it.</param>
    /// <param name="entity">The CLR name of the entity, for errors.</param>
    /// <param name="table">The table name, for errors.</param>
    /// <param name="columnName">The column name, for errors.</param>
    /// <param name="hashColumn">The name of the hidden keyed-hash column of a searchable field (card P1.F16.5), or null.</param>
    public ProtectedColumn(int column, PropertyMetadata property, string entity, string table, string columnName, string? hashColumn = null)
    {
        Column = column;
        HashColumn = hashColumn;
        Property = property;
        // Safe: only built for a property with protection.
        Protection = property.Protection!;
        Field = new ValueCodec.Field(entity, table, columnName, property);
    }

    /// <summary>The index of the column in the entity's table.</summary>
    public int Column { get; }

    /// <summary>The hidden keyed-hash column of a searchable field, which only the stored table has (card P1.F16.5); null for a field that is not searchable.</summary>
    public string? HashColumn { get; }

    /// <summary>The property behind the column.</summary>
    public PropertyMetadata Property { get; }

    /// <summary>The declaration of the property.</summary>
    public ProtectionMetadata Protection { get; }

    /// <summary>The names the codec uses in its errors.</summary>
    public ValueCodec.Field Field { get; }

    /// <summary>The field numbers of the references from the entity to its data subject; empty when the entity is the subject; null when the field has no subject.</summary>
    public IReadOnlyList<int>? SubjectPath { get; set; }

    /// <summary>What a value reads as once its key is destroyed: null for a reference type or a nullable value, else the type's default.</summary>
    public object? ErasedValue
    {
        get
        {
            var type = Property.ClrType;
            if (Property.IsNullable || !type.IsValueType || Nullable.GetUnderlyingType(type) is not null)
                return null;
            // The supported types only (SPO0108 and the next codes refuse the others); no reflection, so it stays trim and AOT safe.
            if (type.IsEnum)
                return Enum.ToObject(type, 0);
            if (type == typeof(bool))
                return false;
            if (type == typeof(int))
                return 0;
            if (type == typeof(long))
                return 0L;
            if (type == typeof(decimal))
                return 0m;
            if (type == typeof(double))
                return 0d;
            if (type == typeof(Guid))
                return Guid.Empty;
            if (type == typeof(DateOnly))
                return default(DateOnly);
            if (type == typeof(DateTime))
                return default(DateTime);
            if (type == typeof(DateTimeOffset))
                return default(DateTimeOffset);
            throw new InvalidOperationException("A protected property has a type that cannot be protected.");
        }
    }
}
