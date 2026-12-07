using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.MiddleTier.Client;

/// <summary>
/// Keeps the server's answer to <c>permissions</c> per (token, company selection) until an answer from any route carries a newer security version,
/// another company or token is requested, or a <c>401</c>/<c>403</c> arrives (D-178 (3), card P1.F14.16).
/// </summary>
/// <remarks>
/// The token itself is never kept, only its SHA-256. One cache belongs to one scoped factory, so a Blazor Server circuit never sees another
/// circuit's permissions.
/// </remarks>
internal sealed class PermissionCache
{
    private readonly Lock gate = new();
    private (string Key, SpoPermissionSnapshot Snapshot)? entry;

    public SpoPermissionSnapshot? Find(string? token, IReadOnlyList<Guid> companies)
    {
        var key = KeyOf(token, companies);
        lock (gate)
        {
            if (entry is { } held && held.Key == key)
                return held.Snapshot;
            entry = null; // another token or company selection drops the old snapshot
            return null;
        }
    }

    public void Store(string? token, IReadOnlyList<Guid> companies, SpoPermissionSnapshot snapshot)
    {
        var key = KeyOf(token, companies);
        lock (gate)
            entry = (key, snapshot);
    }

    /// <summary>
    /// Drops the cached snapshot when any server response reports a security version different from (or newer than) the snapshot's version.
    /// </summary>
    public void ObserveVersion(long securityVersion)
    {
        lock (gate)
        {
            if (entry is { } held && securityVersion != held.Snapshot.SecurityVersion)
                entry = null;
        }
    }

    public void Clear()
    {
        lock (gate)
            entry = null;
    }

    private static string KeyOf(string? token, IReadOnlyList<Guid> companies) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token ?? ""))) + "|" + SpoWireProtocol.FormatCompanies(companies);
}
