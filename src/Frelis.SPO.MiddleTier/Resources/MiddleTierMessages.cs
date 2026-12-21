using System.Globalization;
using System.Resources;
using Frelis.SPO.Abstractions.Localization;

namespace Frelis.SPO.MiddleTier.Resources;

/// <summary>Reads the middle tier's user-visible messages from the embedded <c>MiddleTierMessages</c> resources (D-40, D-41).</summary>
/// <remarks>Messages name a class, an option or an environment, never a value of a request. An unsupported culture falls back to English.</remarks>
internal static class MiddleTierMessages
{
    private static readonly ResourceManager Resources =
        new("Frelis.SPO.MiddleTier.Resources.MiddleTierMessages", typeof(MiddleTierMessages).Assembly);

    internal static string AuthenticationMissing => Get(nameof(AuthenticationMissing));

    internal static string IdentityMappingMissing => Get(nameof(IdentityMappingMissing));

    internal static string AnonymousOutsideDevelopment(string environment) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(AnonymousOutsideDevelopment)), environment);

    internal static string ExposedClassUnknown(string type) => string.Format(CultureInfo.CurrentUICulture, Get(nameof(ExposedClassUnknown)), type);

    internal static string ExposedSecurityTable(string type) => string.Format(CultureInfo.CurrentUICulture, Get(nameof(ExposedSecurityTable)), type);

    internal static string MiddleTierNotAdded => Get(nameof(MiddleTierNotAdded));

    internal static string MiddleTierAlreadyAdded => Get(nameof(MiddleTierAlreadyAdded));

    internal static string DefaultLayerMissing => Get(nameof(DefaultLayerMissing));

    internal static string RequestLogMissing => Get(nameof(RequestLogMissing));

    internal static string CursorKeysMissing(string environment) => string.Format(CultureInfo.CurrentUICulture, Get(nameof(CursorKeysMissing)), environment);

    internal static string ActionNameInvalid => Get(nameof(ActionNameInvalid));

    internal static string ActionNameMapped(string action) => string.Format(CultureInfo.CurrentUICulture, Get(nameof(ActionNameMapped)), action);

    internal static string ActionPolicyMissing(string action) => string.Format(CultureInfo.CurrentUICulture, Get(nameof(ActionPolicyMissing)), action);

    internal static string AuthorizationMissing => Get(nameof(AuthorizationMissing));

    internal static string ActionPolicyUnknown(string action, string policy) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ActionPolicyUnknown)), action, policy);

    internal static string ActionTypeIsEntity(string action, string type) => string.Format(CultureInfo.CurrentUICulture, Get(nameof(ActionTypeIsEntity)), action, type);

    internal static string ActionTypeUnknown(string action, string type) => string.Format(CultureInfo.CurrentUICulture, Get(nameof(ActionTypeUnknown)), action, type);

    internal static string SecurityServiceMissing => Get(nameof(SecurityServiceMissing));

    internal static string ContextItemKeyInvalid(string key) => string.Format(CultureInfo.CurrentUICulture, Get(nameof(ContextItemKeyInvalid)), key);

    internal static string ContextItemTypeRefused(string key) => string.Format(CultureInfo.CurrentUICulture, Get(nameof(ContextItemTypeRefused)), key);

    internal static string SharedItemsTooLarge(string key, int items, int bytes) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(SharedItemsTooLarge)), key, items, bytes);

    private static string Get(string name) =>
        SpoLocalization.GetString(Resources, nameof(MiddleTierMessages), name)
        ?? throw new InvalidOperationException($"Missing MiddleTier resource '{name}'.");
}
