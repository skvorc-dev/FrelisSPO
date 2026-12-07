using System.Collections.Concurrent;
using Frelis.SPO.Abstractions.Exceptions;

namespace Frelis.SPO.Core.Protection;

/// <summary>
/// Encrypts and decrypts the values of protected columns for a model (D-93, card P1.F16.4): the value codec and the counters of what it did.
/// </summary>
/// <remarks>
/// It knows no database and no key store: the ObjectSpace gets the key and the bound data and hands them here. The counters are for the tests,
/// which prove that a field the context may not read is never decrypted. Nothing in an error, a trace or an event comes from here but names:
/// the codec's own errors name the entity and the property only.
/// </remarks>
internal sealed class ProtectionRuntime
{
    private readonly ValueCodec codec;
    private readonly ConcurrentDictionary<(string Entity, string Property), long> openedBy = new();
    private long opened;
    private long sealedCount;

    /// <summary>A runtime with the system's random source.</summary>
    public ProtectionRuntime() => codec = new ValueCodec();

    /// <summary>A runtime with a given random source, for test vectors.</summary>
    internal ProtectionRuntime(ValueCodec.RandomFill random) => codec = new ValueCodec(random);

    /// <summary>How many values this runtime decrypted.</summary>
    public long Opened => Interlocked.Read(ref opened);

    /// <summary>How many values this runtime encrypted.</summary>
    public long Sealed => Interlocked.Read(ref sealedCount);

    /// <summary>How many values of one property this runtime decrypted.</summary>
    public long OpenedOf(string entity, string property) => openedBy.TryGetValue((entity, property), out var count) ? count : 0;

    /// <summary>The stored bytes of a value, under a key.</summary>
    /// <exception cref="Frelis.SPO.Core.Data.SpoValueException">The value is not UTC, too long, does not fit its precision or is not valid Unicode.</exception>
    public byte[] Seal(ProtectedColumn column, object value, UnwrappedKey key, ReadOnlySpan<byte> boundData)
    {
        var stored = codec.Encrypt(column.Field, value, key.Id, key.Key, boundData);
        Interlocked.Increment(ref sealedCount);
        return stored;
    }

    /// <summary>The id of the key a stored value names.</summary>
    /// <exception cref="SpoCiphertextInvalidException">The bytes are too short or of an unknown version.</exception>
    public static Guid KeyIdOf(ProtectedColumn column, ReadOnlySpan<byte> stored) => ValueCodec.ReadKeyId(column.Field, stored);

    /// <summary>The value of stored bytes, opened with the key they name.</summary>
    /// <exception cref="SpoCiphertextInvalidException">The bytes do not open under this key, row, field, company and tenant (SPO1316).</exception>
    public object Open(ProtectedColumn column, ReadOnlySpan<byte> stored, UnwrappedKey key, ReadOnlySpan<byte> boundData)
    {
        var value = codec.Decrypt(column.Field, stored, key.Id, key.Key, boundData);
        Interlocked.Increment(ref opened);
        openedBy.AddOrUpdate((column.Field.Entity, column.Field.Property.ClrName), 1, static (_, count) => count + 1);
        return value;
    }
}
