using System.Collections.Frozen;
using Fido2NetLib;

namespace Frelis.SPO.Security;

internal sealed record PasskeyOptions(string RelyingPartyId, FrozenSet<string> Origins)
{
    internal static PasskeyOptions Parse(string relyingPartyId, string[] origins)
    {
        if (relyingPartyId is null || relyingPartyId.Length > 253 || relyingPartyId.EndsWith('.')
            || Uri.CheckHostName(relyingPartyId) != UriHostNameType.Dns || origins is not { Length: > 0 and <= 16 })
            throw SpoSecurityException.PasskeyConfiguration();

        relyingPartyId = relyingPartyId.ToLowerInvariant();
        HashSet<string> allowed = new(StringComparer.Ordinal);
        foreach (var text in origins)
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
                || uri.HostNameType != UriHostNameType.Dns || uri.UserInfo.Length != 0
                || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0
                || (uri.IdnHost != relyingPartyId && !uri.IdnHost.EndsWith("." + relyingPartyId, StringComparison.Ordinal)))
                throw SpoSecurityException.PasskeyConfiguration();
            var origin = uri.GetLeftPart(UriPartial.Authority);
            if (!string.Equals(text, origin, StringComparison.Ordinal) && !string.Equals(text, origin + "/", StringComparison.Ordinal))
                throw SpoSecurityException.PasskeyConfiguration();
            allowed.Add(origin);
        }
        return new(relyingPartyId, allowed.ToFrozenSet(StringComparer.Ordinal));
    }

    internal Fido2Configuration CreateConfiguration() => new()
    {
        RPID = RelyingPartyId,
        RPName = RelyingPartyId,
        Origins = Origins,
        Timeout = 300_000,
        ChallengeSize = 32,
    };
}
