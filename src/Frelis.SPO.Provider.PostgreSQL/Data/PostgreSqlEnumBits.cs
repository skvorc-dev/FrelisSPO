using System.Runtime.CompilerServices;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

/// <summary>Moves an enum value to and from its number without boxing; the width and signedness are fixed per enum type once.</summary>
internal static class PostgreSqlEnumBits<TEnum>
    where TEnum : struct, Enum
{
    private static readonly int Size = Unsafe.SizeOf<TEnum>();
    private static readonly bool Signed = Enum.GetUnderlyingType(typeof(TEnum)) == typeof(sbyte)
        || Enum.GetUnderlyingType(typeof(TEnum)) == typeof(short)
        || Enum.GetUnderlyingType(typeof(TEnum)) == typeof(int)
        || Enum.GetUnderlyingType(typeof(TEnum)) == typeof(long);

    public static long ToInt64(TEnum value) => Size switch
    {
        1 => Signed ? Unsafe.As<TEnum, sbyte>(ref value) : Unsafe.As<TEnum, byte>(ref value),
        2 => Signed ? Unsafe.As<TEnum, short>(ref value) : Unsafe.As<TEnum, ushort>(ref value),
        4 => Signed ? Unsafe.As<TEnum, int>(ref value) : Unsafe.As<TEnum, uint>(ref value),
        _ => unchecked((long)Unsafe.As<TEnum, ulong>(ref value)),
    };

    // A number outside the enum's underlying type is rejected, never truncated.
    public static TEnum FromInt64(long number)
    {
        TEnum result = default;
        switch (Size)
        {
            case 1:
                Unsafe.As<TEnum, byte>(ref result) = unchecked((byte)number);
                break;
            case 2:
                Unsafe.As<TEnum, ushort>(ref result) = unchecked((ushort)number);
                break;
            case 4:
                Unsafe.As<TEnum, uint>(ref result) = unchecked((uint)number);
                break;
            default:
                Unsafe.As<TEnum, ulong>(ref result) = unchecked((ulong)number);
                break;
        }
        return ToInt64(result) == number ? result : throw new OverflowException();
    }
}
