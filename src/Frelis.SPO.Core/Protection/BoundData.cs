using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Core.Protection;

/// <summary>
/// The bytes an encrypted value is bound to (D-93, card P1.F16.2a): the associated data of the encryption and the input of the
/// key derivation, so a ciphertext moved to another tenant, company, entity, field or row does not decrypt.
/// </summary>
/// <remarks>
/// Their layout is written down in one place: <c>docs/architecture/audit-and-personal-data.md</c>, "Stored formats". The text of a
/// row key is built from the typed key, no culture takes part, and it does not depend on how a provider stores the key.
/// </remarks>
internal static class BoundData
{
    private const int IdLength = 16;
    private const int FixedLength = 1 + 3 * IdLength + sizeof(int);

    /// <summary>Builds the bound data of one field of one row.</summary>
    /// <param name="tenantId">The tenant of the row, or <see cref="Guid.Empty"/> without tenant mode.</param>
    /// <param name="companyId">The company of the row, or <see cref="Guid.Empty"/> for a row that belongs to none.</param>
    /// <param name="declaringEntity">The entity that declares the property.</param>
    /// <param name="fieldNumber">The field number of the property, positive.</param>
    /// <param name="rowKey">The key of the row: a <see cref="Guid"/>, <see cref="string"/>, <see cref="int"/> or <see cref="long"/>.</param>
    /// <exception cref="ArgumentException">The key is of another type or is text that is not valid Unicode. The message holds no key.</exception>
    public static byte[] Create(Guid tenantId, Guid companyId, EntityId declaringEntity, int fieldNumber, object rowKey)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fieldNumber);
        var text = RowKeyText(rowKey);
        byte[] data;
        try
        {
            data = new byte[FixedLength + PlainForm.Utf8.GetByteCount(text)];
            PlainForm.Utf8.GetBytes(text, data.AsSpan(FixedLength));
        }
        catch (EncoderFallbackException)
        {
            // The fallback's own message quotes the character, so it is not passed on.
            throw new ArgumentException("The row key is not valid Unicode text.", nameof(rowKey));
        }
        var rest = data.AsSpan();
        rest[0] = CipherHeader.Version;
        rest = rest[1..];
        foreach (var id in (ReadOnlySpan<Guid>)[tenantId, companyId, declaringEntity.Value])
        {
            // Safe: the buffer was sized for the three ids.
            id.TryWriteBytes(rest, bigEndian: true, out _);
            rest = rest[IdLength..];
        }
        BinaryPrimitives.WriteInt32BigEndian(rest, fieldNumber);
        return data;
    }

    /// <summary>The one text form of a row key, the same in every culture and for every provider.</summary>
    /// <exception cref="ArgumentException">The key is of another type. The message holds no key.</exception>
    public static string RowKeyText(object rowKey)
    {
        ArgumentNullException.ThrowIfNull(rowKey);
        return rowKey switch
        {
            Guid id => id.ToString("D"),
            string s => s,
            int number => number.ToString(CultureInfo.InvariantCulture),
            long number => number.ToString(CultureInfo.InvariantCulture),
            _ => throw new ArgumentException("A row key is a Guid, a string, an int or a long.", nameof(rowKey)),
        };
    }
}
