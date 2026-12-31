using System.Globalization;
using System.Resources;
using Frelis.SPO.Abstractions.Localization;

namespace Frelis.SPO.MiddleTier.Client.Resources;

/// <summary>Reads the client's user-visible messages from the embedded <c>ClientMessages</c> resources (D-40, D-41).</summary>
/// <remarks>Messages name a status, a limit or an option, never a token, a body or a value of a request. An unsupported culture falls back to English.</remarks>
internal static class ClientMessages
{
    private static readonly ResourceManager Resources =
        new("Frelis.SPO.MiddleTier.Client.Resources.ClientMessages", typeof(ClientMessages).Assembly);

    internal static string SyncTokenMissing => Get(nameof(SyncTokenMissing));

    internal static string Redirected(int status) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(Redirected)), status);

    internal static string ResponseTooLarge(long max) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ResponseTooLarge)), max);

    internal static string Unreachable => Get(nameof(Unreachable));

    internal static string ActionNameInvalid => Get(nameof(ActionNameInvalid));

    internal static string ActionRequestIdInvalid => Get(nameof(ActionRequestIdInvalid));

    internal static string ActionTypeUnknown(string type) => string.Format(CultureInfo.CurrentUICulture, Get(nameof(ActionTypeUnknown)), type);

    internal static string UnexpectedAnswer(int status) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(UnexpectedAnswer)), status);

    internal static string NotCommitted => Get(nameof(NotCommitted));

    internal static string ServerRefused(string code, int status) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ServerRefused)), code, status);

    internal static string ProtocolVersionMismatch(string requested, string supported) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ProtocolVersionMismatch)), requested, supported);

    internal static string BaseAddressInvalid => Get(nameof(BaseAddressInvalid));

    internal static string HttpNotAllowed => Get(nameof(HttpNotAllowed));

    internal static string HandlerRedirects => Get(nameof(HandlerRedirects));

    internal static string ClientAlreadyAdded => Get(nameof(ClientAlreadyAdded));

    internal static string LimitInvalid => Get(nameof(LimitInvalid));

    private static string Get(string name) =>
        SpoLocalization.GetString(Resources, nameof(ClientMessages), name)
        ?? throw new InvalidOperationException($"Missing client resource '{name}'.");
}
