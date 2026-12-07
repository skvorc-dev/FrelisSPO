using System.Security.Cryptography;

namespace Frelis.SPO.Core.Protection;

/// <summary>A key the chain unwrapped for one use (D-93, card P1.F16.3c): a copy, so it is the caller's to zero.</summary>
/// <remarks>Dispose zeroes the bytes. A destroyed key has a tombstone and no bytes: <see cref="IsDestroyed"/>.</remarks>
internal sealed class UnwrappedKey : IDisposable
{
    private UnwrappedKey(Guid id, KeyKind kind, byte[] key, bool isDestroyed)
    {
        Id = id;
        Kind = kind;
        Key = key;
        IsDestroyed = isDestroyed;
    }

    /// <summary>The key id, which the header of a value names.</summary>
    public Guid Id { get; }

    public KeyKind Kind { get; }

    /// <summary>The 32 key bytes; empty for a destroyed key.</summary>
    public byte[] Key { get; }

    /// <summary>True for a key whose bytes were destroyed: the values under it are erased.</summary>
    public bool IsDestroyed { get; }

    public static UnwrappedKey Live(Guid id, KeyKind kind, byte[] key) => new(id, kind, key, false);

    public static UnwrappedKey Destroyed(Guid id, KeyKind kind) => new(id, kind, [], true);

    public void Dispose() => CryptographicOperations.ZeroMemory(Key);
}
