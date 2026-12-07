using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Remote;

/// <summary>How the value of one slot travels: its <see cref="SpoWireKind"/>, the enum type for an enum slot, and whether <c>null</c> is allowed.</summary>
/// <remarks>Chosen from the generated metadata (<see cref="PropertyMetadata.ClrType"/>, already unwrapped from <see cref="Nullable{T}"/>), never by reflection over members.</remarks>
internal readonly record struct SpoWireType(SpoWireKind Kind, Type? EnumType, bool IsNullable)
{
    /// <summary>The wire type of a property; a reference property travels as its target's key.</summary>
    /// <exception cref="SpoWireException">The property type has no wire form (SPO1200).</exception>
    public static SpoWireType Of(PropertyMetadata property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return TryKindOf(property.ClrType, property.EnumUnderlyingType, out var kind, out var enumType)
            ? new SpoWireType(kind, enumType, property.IsNullable)
            : throw new SpoWireException(WireMessages.WireValueUnsupported(property.ClrType.Name));
    }

    /// <summary>The wire type of a CLR type; <see cref="Nullable{T}"/> is unwrapped and makes the type nullable.</summary>
    /// <exception cref="SpoWireException">The type has no wire form (SPO1200).</exception>
    public static SpoWireType Of(Type clrType)
    {
        ArgumentNullException.ThrowIfNull(clrType);
        var underlying = Nullable.GetUnderlyingType(clrType);
        var type = underlying ?? clrType;
        return TryKindOf(type, type.IsEnum ? Enum.GetUnderlyingType(type) : null, out var kind, out var enumType)
            ? new SpoWireType(kind, enumType, underlying is not null || !type.IsValueType)
            : throw new SpoWireException(WireMessages.WireValueUnsupported(clrType.Name));
    }

    /// <summary>Finds the kind of a non-nullable CLR type; for an enum the kind of its underlying type, and <paramref name="enumType"/> is the enum.</summary>
    public static bool TryKindOf(Type type, Type? enumUnderlyingType, out SpoWireKind kind, out Type? enumType)
    {
        ArgumentNullException.ThrowIfNull(type);
        enumType = null;
        if (type.IsEnum)
        {
            if (!TryPrimitive(enumUnderlyingType ?? Enum.GetUnderlyingType(type), out kind))
                return false;
            enumType = type;
            return true;
        }
        return TryPrimitive(type, out kind);
    }

    private static bool TryPrimitive(Type type, out SpoWireKind kind)
    {
        kind = Type.GetTypeCode(type) switch
        {
            TypeCode.Boolean => SpoWireKind.Boolean,
            TypeCode.Byte => SpoWireKind.Byte,
            TypeCode.SByte => SpoWireKind.SByte,
            TypeCode.Int16 => SpoWireKind.Int16,
            TypeCode.UInt16 => SpoWireKind.UInt16,
            TypeCode.Int32 => SpoWireKind.Int32,
            TypeCode.UInt32 => SpoWireKind.UInt32,
            TypeCode.Int64 => SpoWireKind.Int64,
            TypeCode.UInt64 => SpoWireKind.UInt64,
            TypeCode.Single => SpoWireKind.Single,
            TypeCode.Double => SpoWireKind.Double,
            TypeCode.Decimal => SpoWireKind.Decimal,
            TypeCode.Char => SpoWireKind.Char,
            TypeCode.String => SpoWireKind.String,
            TypeCode.DateTime => SpoWireKind.DateTime,
            _ => (SpoWireKind)(-1),
        };
        if ((int)kind >= 0)
            return true;
        if (type == typeof(Guid)) kind = SpoWireKind.Guid;
        else if (type == typeof(DateTimeOffset)) kind = SpoWireKind.DateTimeOffset;
        else if (type == typeof(DateOnly)) kind = SpoWireKind.DateOnly;
        else if (type == typeof(TimeOnly)) kind = SpoWireKind.TimeOnly;
        else if (type == typeof(TimeSpan)) kind = SpoWireKind.TimeSpan;
        else if (type == typeof(byte[])) kind = SpoWireKind.Binary;
        else return false;
        return true;
    }
}
