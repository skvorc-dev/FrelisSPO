using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Data;

/// <summary>Reads the values of a raw SQL result for the providers and builds their typed errors (card P1.F21.2): a message names a member, a column or a type, never a value.</summary>
internal static class RawResult
{
    internal static SpoObjectSpaceException Error(string detail) => new(SpoObjectSpaceException.RawSqlResult, CoreMessages.ObjectSpaceRawSqlResult(detail));

    /// <summary>
    /// Reads one value with the provider's converter. A decimal member never takes a floating-point value (a REAL from arithmetic over text
    /// decimals would be rounded without a word); a value of the wrong shape is the typed error, not an exception of the driver (D-44, D-46).
    /// </summary>
    /// <param name="column">The member's column; its name is the member's.</param>
    /// <param name="incoming">The type the driver reports for the value, for the decimal rule and the message.</param>
    /// <param name="read">The provider's <c>FromStored</c> for this ordinal.</param>
    public static object? Read(SchemaColumn column, Type incoming, Func<object?> read)
    {
        if (column.StorageType == SpoStorageType.Decimal && (incoming == typeof(double) || incoming == typeof(float)))
            throw Error($"member {column.Name}: a decimal arrived as floating point ({incoming.Name})");
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException or ArgumentException)
        {
            throw Error($"member {column.Name}: the column does not fit the type {column.StorageType}");
        }
    }
}
