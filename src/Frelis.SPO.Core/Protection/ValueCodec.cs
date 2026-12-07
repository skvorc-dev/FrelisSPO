using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Data;

namespace Frelis.SPO.Core.Protection;

/// <summary>
/// Encrypts and decrypts one protected value (D-93, card P1.F16.2a): AES-256-GCM under a key derived for this value alone, bound
/// to the tenant, company, entity, field and row of <see cref="BoundData"/>.
/// </summary>
/// <remarks>
/// <para>The key of a value is <c>HKDF-SHA256(person or purpose key, salt, info: bound data)</c>, 32 bytes, with a new random salt
/// of 32 bytes and a random nonce of 12 bytes for every encryption; it is used once, so the limit of random nonces under one key
/// is never near. The layout is <see cref="CipherHeader"/> and the plain bytes are <see cref="PlainForm"/>. Only the .NET
/// cryptography classes are used.</para>
/// <para>The codec is pure: bytes in, bytes out, keys passed in. It knows no database and no key store, and nothing calls it yet.
/// It runs on a server only; <see cref="AesGcm"/> does not exist in a browser. The derived key and its own copy of the plain bytes
/// are zeroed after use; the value the caller holds is the caller's.</para>
/// </remarks>
internal sealed class ValueCodec
{
    /// <summary>The length of a person or purpose key and of the key derived for a value.</summary>
    public const int KeyLength = 32;

    private readonly RandomFill random;

    public ValueCodec() : this(RandomNumberGenerator.Fill)
    {
    }

    /// <summary>A codec with a given source of salts and nonces, for test vectors; production code uses the public constructor.</summary>
    internal ValueCodec(RandomFill random) => this.random = random;

    /// <summary>Fills a salt or a nonce with random bytes.</summary>
    internal delegate void RandomFill(Span<byte> destination);

    /// <summary>The property a value belongs to, with the names its errors give.</summary>
    /// <param name="Entity">The CLR name of the entity class.</param>
    /// <param name="Table">The table of the column.</param>
    /// <param name="Column">The column.</param>
    /// <param name="Property">The metadata of the property: its type and declared sizes.</param>
    internal readonly record struct Field(string Entity, string Table, string Column, PropertyMetadata Property);

    /// <summary>The stored bytes of a value, encrypted under a key derived from <paramref name="key"/>.</summary>
    /// <param name="field">The property.</param>
    /// <param name="value">The value, boxed; not null, since a null value is a NULL column.</param>
    /// <param name="keyId">The id of <paramref name="key"/>, written into the header.</param>
    /// <param name="key">The person or purpose key, 32 bytes.</param>
    /// <param name="boundData">The bound data of the field and row (<see cref="BoundData.Create"/>).</param>
    /// <exception cref="SpoValueException">The value is not UTC (SPO1007), too long (SPO1077), does not fit its declared precision (SPO1039) or is not valid Unicode (SPO1317).</exception>
    public byte[] Encrypt(in Field field, object value, Guid keyId, ReadOnlySpan<byte> key, ReadOnlySpan<byte> boundData)
    {
        ArgumentNullException.ThrowIfNull(value);
        RequireKey(key);
        var plain = Plain(field, value);
        Span<byte> valueKey = stackalloc byte[KeyLength];
        try
        {
            var stored = new byte[CipherHeader.Length + plain.Length + CipherHeader.TagLength];
            CipherHeader.Write(stored, keyId, out var salt, out var nonce);
            random(salt);
            random(nonce);
            DeriveValueKey(key, salt, boundData, valueKey);
            using var cipher = new AesGcm(valueKey, CipherHeader.TagLength);
            cipher.Encrypt(nonce, plain, stored.AsSpan(CipherHeader.Length, plain.Length), stored.AsSpan(CipherHeader.Length + plain.Length),
                boundData);
            return stored;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(valueKey);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>The id of the key a stored value was encrypted under, so the caller can look the key up.</summary>
    /// <exception cref="SpoCiphertextInvalidException">The bytes are too short or of an unknown version.</exception>
    public static Guid ReadKeyId(in Field field, ReadOnlySpan<byte> stored) =>
        CipherHeader.TryReadKeyId(stored, out var keyId) ? keyId : throw Invalid(field);

    /// <summary>The value of stored bytes.</summary>
    /// <param name="field">The property.</param>
    /// <param name="stored">The bytes of the column.</param>
    /// <param name="keyId">The id of <paramref name="key"/>; the header must name it.</param>
    /// <param name="key">The person or purpose key, 32 bytes.</param>
    /// <param name="boundData">The bound data of the field and row the bytes were read from.</param>
    /// <returns>The value, boxed.</returns>
    /// <exception cref="SpoCiphertextInvalidException">The version, a length, the key id, the tag or the plain form is wrong (SPO1316).</exception>
    public object Decrypt(in Field field, ReadOnlySpan<byte> stored, Guid keyId, ReadOnlySpan<byte> key, ReadOnlySpan<byte> boundData)
    {
        RequireKey(key);
        if (ReadKeyId(field, stored) != keyId)
            throw Invalid(field);
        var plain = new byte[stored.Length - CipherHeader.Length - CipherHeader.TagLength];
        Span<byte> valueKey = stackalloc byte[KeyLength];
        try
        {
            DeriveValueKey(key, CipherHeader.Salt(stored), boundData, valueKey);
            using var cipher = new AesGcm(valueKey, CipherHeader.TagLength);
            cipher.Decrypt(CipherHeader.Nonce(stored), stored.Slice(CipherHeader.Length, plain.Length), stored[^CipherHeader.TagLength..], plain,
                boundData);
            return PlainForm.Read(plain, field.Property.ClrType, field.Property.EnumUnderlyingType);
        }
        // Neither exception is passed on: the caller learns which value failed and nothing else.
        catch (AuthenticationTagMismatchException)
        {
            throw Invalid(field);
        }
        catch (FormatException)
        {
            throw Invalid(field);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(valueKey);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>The key of one value.</summary>
    internal static void DeriveValueKey(ReadOnlySpan<byte> key, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> boundData, Span<byte> valueKey) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, key, valueKey, salt, boundData);

    // The checks a plain column gets run on the plain value, before anything is encrypted.
    private static byte[] Plain(in Field field, object value)
    {
        var property = field.Property;
        switch (value)
        {
            case string text when property.MaxLength is { } max && text.Length > max:
                throw SpoValueException.TextTooLong(field.Table, field.Column, max);
            case DateTime time when time.Kind != DateTimeKind.Utc:
                throw SpoValueException.DateTimeNotUtc(field.Table, field.Column);
            case decimal number when property is { Precision: { } precision, Scale: { } scale }:
                if (!DecimalStorage.Fits(number, precision, scale))
                    throw SpoValueException.DecimalNotRepresentable(field.Table, field.Column);
                // Read back with the declared scale, as from a numeric column (D-67).
                value = DecimalStorage.WithScale(number, scale);
                break;
        }
        try
        {
            return PlainForm.Write(value, property.ClrType, property.EnumUnderlyingType);
        }
        catch (EncoderFallbackException)
        {
            // The encoder's exception quotes the character, so it is not passed on.
            throw SpoValueException.TextNotUnicode(field.Table, field.Column);
        }
    }

    private static void RequireKey(ReadOnlySpan<byte> key)
    {
        if (key.Length != KeyLength)
            throw new ArgumentException("A value is encrypted under a key of 32 bytes.", nameof(key));
    }

    private static SpoCiphertextInvalidException Invalid(in Field field) => new(field.Entity, field.Property.ClrName);
}
