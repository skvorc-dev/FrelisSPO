using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Model;

/// <summary>The fail-closed checks a provider factory runs on its settings (card P1.F9.2): the errors name the key, never the value.</summary>
/// <remarks>Internal: the provider packages reach it through <c>InternalsVisibleTo</c>.</remarks>
internal static class SpoProviderSettingsCheck
{
    /// <summary>Throws SPO1135 for the first key, in order, that is not one of <paramref name="known"/>.</summary>
    public static void OnlyKnownKeys(SpoProviderSettings settings, string provider, params string[] known)
    {
        ArgumentNullException.ThrowIfNull(settings);
        foreach (var key in settings.Keys.Order(StringComparer.OrdinalIgnoreCase))
            if (!known.Contains(key, StringComparer.OrdinalIgnoreCase))
                throw new SpoModelException(SpoModelException.ProviderSettingInvalid, CoreMessages.ModelProviderSettingUnknown(provider, key));
    }

    /// <summary>The connection string; a missing or empty one is SPO1135.</summary>
    public static string RequireConnectionString(SpoProviderSettings settings, string provider) =>
        settings.ConnectionString is { Length: > 0 } connectionString && !string.IsNullOrWhiteSpace(connectionString)
            ? connectionString
            : throw new SpoModelException(SpoModelException.ProviderSettingInvalid,
                CoreMessages.ModelProviderSettingInvalid(provider, SpoProviderSettings.ConnectionStringKey));

    /// <summary>A true/false setting; absent is <paramref name="fallback"/>, any other text is SPO1135, which never repeats the value.</summary>
    public static bool Boolean(SpoProviderSettings settings, string provider, string key, bool fallback)
    {
        if (!settings.TryGetValue(key, out var text) || text is null)
            return fallback;
        return bool.TryParse(text.Trim(), out var value)
            ? value
            : throw new SpoModelException(SpoModelException.ProviderSettingInvalid, CoreMessages.ModelProviderSettingInvalid(provider, key));
    }
}
