using System.Collections.Frozen;
using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.Security;

/// <summary>Collects application items while the local security service issues a context.</summary>
/// <remarks>
/// Experimental. Use it synchronously inside <see cref="SpoSecurityOptions.UseContextItems"/>.
/// Keys are ordinal and case-sensitive, at most 128 characters, and cannot start with <c>spo.</c> in any case.
/// A repeated key replaces its previous value. The context can hold 64 items and a total of 64 KiB in the
/// shared item JSON representation.
/// </remarks>
public sealed class SpoSecurityContextItems
{
    private Dictionary<string, (object Value, int Bytes)>? items = new(StringComparer.Ordinal);
    private int bytes;

    internal SpoSecurityContextItems() { }

    /// <summary>Sets an item for the context being issued.</summary>
    /// <typeparam name="T">The type of the item.</typeparam>
    /// <param name="key">The case-sensitive item key.</param>
    /// <param name="value">
    /// A non-null Boolean, int, long, decimal, string, Guid, DateTimeOffset or DateOnly, or a HashSet,
    /// FrozenSet or ImmutableHashSet of string, Guid or int with the default comparer (ordinal for strings).
    /// Sets are stored as immutable snapshots and can be read through IReadOnlySet.
    /// </param>
    /// <exception cref="SpoSecurityException">The key or value is invalid (SPO1394), or the item count or size would exceed the limits (SPO1395).</exception>
    /// <exception cref="InvalidOperationException">The issuance callback has returned.</exception>
    public void SetItem<T>(string key, T value)
    {
        var pending = items ?? throw new InvalidOperationException("The security context items are set already.");
        if (!SpoRemoteItems.IsValidKey(key))
            throw SpoSecurityException.InvalidContextItem();

        var replacing = pending.TryGetValue(key, out var previous);
        if (!replacing && pending.Count == SpoRemoteItems.MaxShared)
            throw SpoSecurityException.ContextItemsOverLimit();

        var remaining = SpoRemoteItems.DefaultMaxSharedBytes - bytes + previous.Bytes;
        if (SpoRemoteItems.CountOfSet(value) > remaining || SpoRemoteItems.SharedTextExceedsLimit(value, remaining))
            throw SpoSecurityException.ContextItemsOverLimit();
        if (!SpoRemoteItems.TryShare(key, value, out var wire, out var canonical))
            throw SpoSecurityException.InvalidContextItem();

        var length = SpoWireJson.Write(wire, SpoWireJsonContext.Default.SpoRemoteItem).Length;
        if (length > remaining)
            throw SpoSecurityException.ContextItemsOverLimit();
        pending[key] = (canonical, length);
        bytes += length - previous.Bytes;
    }

    internal FrozenDictionary<string, object?> Freeze() =>
        items!.ToFrozenDictionary(static item => item.Key, static item => (object?)item.Value.Value, StringComparer.Ordinal);

    internal void Close() => items = null;
}
