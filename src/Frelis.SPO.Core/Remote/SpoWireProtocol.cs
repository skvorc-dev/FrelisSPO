using System.Globalization;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Remote;

/// <summary>Routes and headers of the middle-tier protocol (D-164): every route is a <c>POST</c> under <c>{base}/v1/</c>, JSON both ways.</summary>
internal static class SpoWireProtocol
{
    /// <summary>The protocol version this build speaks; it is the route's first segment, <c>v1</c>.</summary>
    public const int Version = 1;

    public const string VersionSegment = "v1";

    internal const string RouteUnknownCode = "SPO1208";
    private const string VersionMismatchPrefix = "spo.protocol-version.";

    // Only canonical numeric segments can be echoed, even when the remaining route contains arbitrary input.
    internal static string? VersionMismatchReason(string? route)
    {
        var requested = route.AsSpan();
        var slash = requested.IndexOf('/');
        if (slash >= 0)
            requested = requested[..slash];
        return IsVersionSegment(requested) && !requested.SequenceEqual(VersionSegment)
            ? $"{VersionMismatchPrefix}{requested}.{VersionSegment}"
            : null;
    }

    internal static bool TryReadVersionMismatch(string? reason, out string requested, out string supported)
    {
        requested = supported = string.Empty;
        if (reason is null || !reason.StartsWith(VersionMismatchPrefix, StringComparison.Ordinal))
            return false;
        var versions = reason.AsSpan(VersionMismatchPrefix.Length);
        var separator = versions.IndexOf('.');
        if (separator < 0 || !IsVersionSegment(versions[..separator]) || !IsVersionSegment(versions[(separator + 1)..])
            || versions[..separator].SequenceEqual(versions[(separator + 1)..]))
            return false;
        requested = versions[..separator].ToString();
        supported = versions[(separator + 1)..].ToString();
        return true;
    }

    private static bool IsVersionSegment(ReadOnlySpan<char> segment) =>
        segment.Length is >= 2 and <= 11 && segment[0] == 'v' && (segment.Length == 2 || segment[1] != '0')
        && segment[1..].IndexOfAnyExceptInRange('0', '9') < 0
        && int.TryParse(segment[1..], NumberStyles.None, CultureInfo.InvariantCulture, out _);

    public const string SessionRoute = "session";
    public const string ReadRoute = "read";
    public const string ScalarRoute = "scalar";
    public const string CommitRoute = "commit";
    public const string OutcomeRoute = "outcome";

    /// <summary>The read-only permission snapshot route: <c>{base}/v1/permissions</c> (D-178 (3), card P1.F14.16).</summary>
    public const string PermissionsRoute = "permissions";

    /// <summary>The anonymous availability ping, the one route that is a <c>GET</c>: <c>{base}/v1/ping</c> (D-185, card P1.F26.44).</summary>
    public const string PingRoute = "ping";

    /// <summary>The content of one stored file (D-90, card P1.F5d.10): a JSON request; the answer of a success is the content itself.</summary>
    public const string FileRoute = "file";

    /// <summary>The media type of the content a <c>file</c> request answers.</summary>
    public const string ContentMediaType = "application/octet-stream";

    /// <summary>The content of a new file (card P1.F5d.10): the length of a <see cref="SpoRemoteUploadRequest"/> in four bytes, big endian, that request, the content.</summary>
    public const string UploadRoute = "upload";

    /// <summary>The media type of an upload body; no form or plain request of a browser can send it across sites without a preflight.</summary>
    public const string UploadMediaType = "application/vnd.frelis.spo.upload";

    /// <summary>Prefix of a named server action, <c>action/{name}</c>.</summary>
    public const string ActionRoutePrefix = "action/";

    /// <summary>The model fingerprint of <see cref="Model.SpoModelFingerprint"/>; an exact match is required.</summary>
    public const string ModelHeader = "Spo-Model";

    /// <summary>The request id, a client-made UUIDv7 in the <c>D</c> form.</summary>
    public const string RequestHeader = "Spo-Request";

    /// <summary>The company selection: company IDs in the <c>D</c> form separated by commas, the current company first; empty for no selection.</summary>
    public const string CompaniesHeader = "Spo-Companies";

    /// <summary>The tenant's observed security version on a response, so the client drops its cached permission snapshot when a newer version arrives (card P1.F14.16).</summary>
    public const string SecurityVersionHeader = "Spo-Security-Version";

    /// <summary>The media type of every request and answer body.</summary>
    public const string MediaType = "application/json";

    /// <summary>The longest keyset cursor, in characters; a cursor a server signs is never longer.</summary>
    public const int MaxCursorChars = 1024;

    /// <summary>
    /// Whether <paramref name="cursor"/> has the form of a cursor a server issues: 1 to <see cref="MaxCursorChars"/> characters of the base64url
    /// alphabet, unpadded. A remote client refuses any other text as the invalid cursor (SPO1282) before the wire, as a local ObjectSpace does
    /// (card P1.F26.24); the server refuses it as a malformed request, since a correct client never sends it.
    /// </summary>
    public static bool IsCursorText(string cursor) =>
        cursor.Length is > 0 and <= MaxCursorChars && cursor.All(static c => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_');

    /// <summary>Writes a company selection; the first ID is the current company.</summary>
    public static string FormatCompanies(IReadOnlyList<Guid> companies)
    {
        ArgumentNullException.ThrowIfNull(companies);
        return string.Join(',', companies.Select(static c => c.ToString("D")));
    }

    /// <summary>Reads a company selection: distinct, non-empty IDs in the <c>D</c> form, at most <paramref name="max"/>.</summary>
    /// <exception cref="SpoWireException">The header is malformed, repeats an ID, names the empty ID or lists too many (SPO1200).</exception>
    public static Guid[] ParseCompanies(string? header, int max)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(max);
        if (string.IsNullOrEmpty(header))
            return [];
        var parts = header.Split(',');
        if (parts.Length > max)
            throw new SpoWireException(WireMessages.WireCompaniesInvalid(max));
        var result = new Guid[parts.Length];
        var seen = new HashSet<Guid>();
        for (var i = 0; i < parts.Length; i++)
        {
            if (!Guid.TryParseExact(parts[i], "D", out result[i]) || result[i] == Guid.Empty || !seen.Add(result[i]))
                throw new SpoWireException(WireMessages.WireCompaniesInvalid(max));
        }
        return result;
    }

    /// <summary>Reads a request id header: a <see cref="Guid"/> in the <c>D</c> form, version 7.</summary>
    public static bool TryParseRequestId(string? header, out Guid requestId) =>
        Guid.TryParseExact(header, "D", out requestId) && requestId.Version == 7;

    internal static string Route(string route) => string.Create(CultureInfo.InvariantCulture, $"{VersionSegment}/{route}");
}
