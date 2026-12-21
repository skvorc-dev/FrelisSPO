using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.MiddleTier.Client;

/// <summary>Keeps the server's answer to <c>session</c> per (token, company selection) for a short time, so two ObjectSpaces in a row make one call.</summary>
/// <remarks>
/// The token itself is never kept, only its SHA-256. A new token, a <c>401</c> or <c>403</c>, or the end of the duration drops the answer. One cache
/// belongs to one factory, and the factory is scoped, so a Blazor Server circuit never sees another circuit's session.
/// </remarks>
internal sealed class SessionCache(TimeSpan duration, TimeProvider clock)
{
    private readonly Lock gate = new();
    private (RemoteCacheKey Key, SpoRemoteSession Session, long Expires)? entry;

    public SpoRemoteSession? Find(string? token, IReadOnlyList<Guid> companies)
    {
        if (duration <= TimeSpan.Zero)
            return null;
        var key = RemoteCacheKey.Hash(token);
        lock (gate)
        {
            if (entry is { } held && held.Key.Matches(key, companies) && clock.GetTimestamp() < held.Expires)
                return held.Session;
            entry = null; // another token or companies, or too old
            return null;
        }
    }

    public void Store(string? token, IReadOnlyList<Guid> companies, SpoRemoteSession session)
    {
        if (duration <= TimeSpan.Zero)
            return;
        var expires = clock.GetTimestamp() + (long)(duration.TotalSeconds * clock.TimestampFrequency);
        lock (gate)
            entry = (RemoteCacheKey.Create(token, companies), session, expires);
    }

    public void Clear()
    {
        lock (gate)
            entry = null;
    }
}
