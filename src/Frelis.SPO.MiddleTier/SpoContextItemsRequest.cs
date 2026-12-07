using System.Collections.Frozen;
using System.Security.Claims;
using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.MiddleTier;

/// <summary>What the function of <see cref="SpoMiddleTierOptions.UseContextItems"/> gets for one request, and where it sets the items (card P1.F26.45).</summary>
/// <remarks>
/// <para>Experimental (D-64). Valid only while the function runs: a later call to <see cref="SetItem"/> or <see cref="SetSharedItem"/> throws, and
/// <see cref="Services"/> is disposed. Not thread-safe.</para>
/// <para>Keys are case-sensitive, 1 to 128 characters, and never start with <c>spo.</c> in any case (FrankenSPO's own items); setting a key again
/// replaces its item, shared or not.</para>
/// </remarks>
public sealed class SpoContextItemsRequest
{
    private readonly Dictionary<string, object?> items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (SpoRemoteItem Wire, int Bytes)> shared = new(StringComparer.Ordinal);
    private readonly int maxSharedBytes;
    private long sharedBytes;
    private bool closed;

    internal SpoContextItemsRequest(SpoRemoteIdentity identity, IReadOnlyList<Guid> companyIds, ClaimsPrincipal user, IServiceProvider services, int maxSharedBytes)
    {
        Identity = identity;
        CompanyIds = companyIds;
        User = user;
        Services = services;
        this.maxSharedBytes = maxSharedBytes;
    }

    /// <summary>The caller's identity as <c>MapIdentity</c> built it.</summary>
    public SpoRemoteIdentity Identity { get; }

    /// <summary>The companies this request selects, checked against the identity, the current one first; empty outside company mode and for a request without a selection.</summary>
    public IReadOnlyList<Guid> CompanyIds { get; }

    /// <summary>The authenticated user of the request.</summary>
    public ClaimsPrincipal User { get; }

    /// <summary>A dependency-injection scope of its own, for this call only.</summary>
    /// <remarks>
    /// An <c>ISpoObjectSpace</c> resolved here runs as the caller (user, tenant, companies, row filters, field grants) without application items,
    /// and is not the ObjectSpace of the request; read what the items need and do not write in it. In company mode it needs a company in
    /// <see cref="CompanyIds"/>. Do not resolve the scoped ObjectSpace from the request's own services instead: the request then fails. Do not
    /// keep anything of this scope in an item.
    /// </remarks>
    public IServiceProvider Services { get; }

    /// <summary>Sets an item of the server's context that the client does not get.</summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="key">The case-sensitive key.</param>
    /// <param name="value">The value, of any type; a mutable object is kept by reference: treat it as read-only.</param>
    /// <exception cref="SpoMiddleTierException">The key is not allowed (<c>SPO1245</c>).</exception>
    /// <exception cref="InvalidOperationException">The function has returned.</exception>
    public void SetItem<T>(string key, T value)
    {
        Check(key);
        Unshare(key);
        items[key] = value;
    }

    /// <summary>Sets an item of the server's context that the client's context also gets, read-only, with the <c>session</c> answer.</summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="key">The case-sensitive key.</param>
    /// <param name="value">
    /// A <c>bool</c>, <c>int</c>, <c>long</c>, <c>decimal</c>, <c>string</c>, <c>Guid</c>, <c>DateTimeOffset</c> or <c>DateOnly</c>, or a
    /// <c>HashSet</c>, <c>FrozenSet</c> or <c>ImmutableHashSet</c> of <c>string</c>, <c>Guid</c> or <c>int</c> with the default (for strings:
    /// ordinal) comparer, without a null.
    /// </param>
    /// <remarks>
    /// Both sides keep a copy of a set: read it as <c>IReadOnlySet&lt;T&gt;</c>, whatever type was set, with
    /// <c>TryGetItem&lt;IReadOnlySet&lt;string&gt;&gt;</c>. A client sees the value as of its <c>session</c> answer, which it may reuse
    /// (<c>SpoMiddleTierClientOptions.SessionCacheDuration</c>); an ObjectSpace keeps its context for its whole life. Share only what the user may
    /// see.
    /// </remarks>
    /// <exception cref="SpoMiddleTierException">The key or the value is not allowed (<c>SPO1245</c>), or the shared items are past a limit (<c>SPO1246</c>).</exception>
    /// <exception cref="InvalidOperationException">The function has returned.</exception>
    public void SetSharedItem<T>(string key, T value)
    {
        Check(key);
        // A set with more elements than the byte limit cannot fit it: refused before it is copied.
        if (SpoRemoteItems.CountOfSet(value) > maxSharedBytes)
            throw PastLimit(key);
        if (!SpoRemoteItems.TryShare(key, value, out var wire, out var canonical))
            throw SpoMiddleTierException.ContextItemTypeRefused(key);
        var bytes = SpoWireJson.Write(wire, SpoWireJsonContext.Default.SpoRemoteItem).Length;
        var replaced = shared.TryGetValue(key, out var earlier);
        var total = sharedBytes - (replaced ? earlier.Bytes : 0) + bytes;
        if (total > maxSharedBytes || (!replaced && shared.Count == SpoRemoteItems.MaxShared))
            throw PastLimit(key);
        sharedBytes = total;
        shared[key] = (wire, bytes);
        items[key] = canonical;
    }

    internal void Close() => closed = true;

    internal FrozenDictionary<string, object?> Items() => items.ToFrozenDictionary(StringComparer.Ordinal);

    // In key order, so equal items make an equal answer.
    internal IReadOnlyList<SpoRemoteItem>? Shared() =>
        shared.Count == 0 ? null : [.. shared.OrderBy(static s => s.Key, StringComparer.Ordinal).Select(static s => s.Value.Wire)];

    private void Check(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (closed)
            throw new InvalidOperationException("The context items of this request are set already.");
        if (!SpoRemoteItems.IsValidKey(key))
            throw SpoMiddleTierException.ContextItemKeyInvalid(key);
    }

    private void Unshare(string key)
    {
        if (shared.Remove(key, out var earlier))
            sharedBytes -= earlier.Bytes;
    }

    private SpoMiddleTierException PastLimit(string key) => SpoMiddleTierException.SharedItemsPastLimit(key, SpoRemoteItems.MaxShared, maxSharedBytes);
}
