using System.Security.Cryptography;

namespace Frelis.SPO.Core.Protection;

/// <summary>The keys one transaction made, held until it commits (D-93, card P1.F16.3c).</summary>
/// <remarks>
/// A key made inside a transaction that is rolled back does not exist; if the chain had cached "this slot uses key X" at once, a later save
/// would write values under a key no row holds. So the chain keeps what a transaction made here: the transaction itself finds its own keys
/// again, and only <see cref="Publish"/>, called after the commit, lets other transactions use them from the cache. Disposing without
/// publishing (a rollback) just zeroes them.
/// </remarks>
internal sealed class KeyScope(Guid tenantId) : IDisposable
{
    private readonly List<(KeyKind Kind, string Owner, Guid Id, byte[] Key)> made = [];

    /// <summary>The tenant whose keys this scope makes.</summary>
    public Guid TenantId { get; } = tenantId;

    /// <summary>How many keys the scope holds; for the tests.</summary>
    public int Count => made.Count;

    internal bool TryFind(KeyKind kind, string owner, out Guid id, out byte[] key)
    {
        foreach (var entry in made)
        {
            if (entry.Kind == kind && string.Equals(entry.Owner, owner, StringComparison.Ordinal))
            {
                id = entry.Id;
                key = (byte[])entry.Key.Clone();
                return true;
            }
        }
        id = Guid.Empty;
        key = [];
        return false;
    }

    internal void Add(KeyKind kind, string owner, Guid id, ReadOnlySpan<byte> key) => made.Add((kind, owner, id, key.ToArray()));

    internal IEnumerable<(KeyKind Kind, string Owner, Guid Id, byte[] Key)> Made => made;

    /// <summary>
    /// Drops, and zeroes, the keys made after the first <paramref name="count"/>. A savepoint that is rolled back takes the keys its statements made with
    /// it, so the scope must not hand them on or find them again.
    /// </summary>
    public void Truncate(int count)
    {
        for (var i = made.Count - 1; i >= count && i >= 0; i--)
        {
            CryptographicOperations.ZeroMemory(made[i].Key);
            made.RemoveAt(i);
        }
    }

    /// <summary>Hands the scope's keys to the chain's cache. Call it after the transaction committed.</summary>
    public void Publish(KeyChain chain)
    {
        ArgumentNullException.ThrowIfNull(chain);
        chain.Publish(this);
    }

    /// <summary>Zeroes the keys.</summary>
    public void Dispose()
    {
        foreach (var entry in made)
            CryptographicOperations.ZeroMemory(entry.Key);
        made.Clear();
    }
}
