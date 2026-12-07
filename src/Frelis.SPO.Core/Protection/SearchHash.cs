using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Data;

namespace Frelis.SPO.Core.Protection;

/// <summary>The keyed hash of a searchable protected field (D-93, card P1.F16.5): <c>HMAC-SHA256(search key of the tenant, normalized value)</c>, 32 bytes.</summary>
/// <remarks>
/// <para><b>Input.</b> A text is normalized (<see cref="Normalizer"/>) and taken as strict UTF-8, without a length prefix. Any other type is its canonical bytes: the
/// plain form of <see cref="PlainForm"/>, except a decimal without trailing zeros (so 1.0 and 1.00 are one value, as they are in a plain column), a
/// <see cref="DateTimeOffset"/> as the ticks of its UTC moment, and a double with negative zero as zero. The layout is written down in one place:
/// <c>docs/architecture/audit-and-personal-data.md</c>, "Stored formats".</para>
/// <para><b>Key.</b> The search key of the tenant (<see cref="KeyKind.Search"/>), a purpose key under the tenant root: another tenant's hashes of the same value
/// differ. Everyone with the database sees which rows hold an equal value (equal hashes); that is the price of an exact search, and the documentation says it.</para>
/// <para><b>Comparison.</b> The database compares the hashes (an equality or an index lookup); FrankenSPO never compares a secret with a non-constant-time
/// comparison itself. <see cref="Equal"/> is for code that has both hashes in memory and compares in constant time.</para>
/// </remarks>
internal static class SearchHash
{
    /// <summary>The length of a hash.</summary>
    public const int Length = 32;

    /// <summary>The hash of a value.</summary>
    /// <param name="searchKey">The tenant's search key, 32 bytes.</param>
    /// <param name="property">The protected property: its type and its normalization.</param>
    /// <param name="value">The value, boxed, of the property's type; not null.</param>
    /// <param name="table">The table, for errors.</param>
    /// <param name="column">The column, for errors.</param>
    /// <exception cref="SpoValueException">The text is not valid Unicode (SPO1317), or a date and time is not UTC (SPO1007).</exception>
    /// <exception cref="ArgumentException">The key is not 32 bytes, or the value is not of the property's type. The message holds no value.</exception>
    public static byte[] Compute(ReadOnlySpan<byte> searchKey, PropertyMetadata property, object value, string table, string column)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(value);
        if (searchKey.Length != ValueCodec.KeyLength)
            throw new ArgumentException("The search key is 32 bytes.", nameof(searchKey));
        var input = Canonical(property, value, table, column);
        try
        {
            return HMACSHA256.HashData(searchKey, input);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(input);
        }
    }

    /// <summary>Whether two hashes are equal; the time it takes does not depend on where they differ.</summary>
    public static bool Equal(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right) => CryptographicOperations.FixedTimeEquals(left, right);

    /// <summary>The bytes a value is hashed over: the one form of everything that must match.</summary>
    internal static byte[] Canonical(PropertyMetadata property, object value, string table, string column)
    {
        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        if (property.EnumUnderlyingType is null && value.GetType() != type)
            throw new ArgumentException("The value is not of the type of the property.", nameof(value));
        try
        {
            switch (value)
            {
                case string text when type == typeof(string):
                    return PlainForm.Utf8.GetBytes(Normalizer.Apply(text, property.Protection?.Normalize ?? SpoNormalize.None));
                case decimal number when type == typeof(decimal):
                    // Dividing by one with the most decimals a decimal has drops the trailing zeros and nothing else.
                    return PlainForm.Write(number == 0 ? 0m : number / 1.000000000000000000000000000000000m, type, null);
                case DateTime time when type == typeof(DateTime):
                    return time.Kind == DateTimeKind.Utc ? PlainForm.Write(value, type, null) : throw SpoValueException.DateTimeNotUtc(table, column);
                case DateTimeOffset moment when type == typeof(DateTimeOffset):
                    return PlainForm.Write(new DateTime(moment.UtcTicks, DateTimeKind.Utc), typeof(DateTime), null);
                case double number when type == typeof(double):
                    return PlainForm.Write(number == 0 ? 0d : number, type, null);
                default:
                    return PlainForm.Write(value, type, property.EnumUnderlyingType);
            }
        }
        catch (Exception failure) when (failure is ArgumentException or EncoderFallbackException)
        {
            // The normalization's and the encoder's messages both quote the text, so neither is passed on.
            throw SpoValueException.TextNotUnicode(table, column);
        }
    }
}
