using System.Globalization;
using System.Resources;
using System.Text;
using System.Text.RegularExpressions;
using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Localization;

/// <summary>Registers application translations for Frelis SPO runtime messages.</summary>
public static class SpoLocalization
{
    private static Dictionary<string, Dictionary<string, string>>? catalogs;

    /// <summary>Adds or replaces translations for a named UI culture.</summary>
    /// <param name="culture">The named culture that uses these translations.</param>
    /// <param name="translations">Application text keyed by case-sensitive resource group and name, separated by a period.</param>
    /// <remarks>
    /// Register trusted application text at startup. Lookups use the current UI culture and its parents before the built-in
    /// resources. The registry copies the supplied entries. Later registrations replace only the keys they supply.
    /// </remarks>
    /// <exception cref="ArgumentException">The culture has no name, a key is unknown, or a translation changes the required format items or error codes.</exception>
    public static void RegisterCulture(CultureInfo culture, IReadOnlyDictionary<string, string> translations)
    {
        ArgumentNullException.ThrowIfNull(culture);
        ArgumentNullException.ThrowIfNull(translations);
        if (culture.Name.Length == 0)
            throw new ArgumentException(AbstractionsMessages.LocalizationNamedCultureRequired, nameof(culture));
        if (translations.Count == 0)
            return;

        var additions = new Dictionary<string, string>(translations.Count, StringComparer.Ordinal);
        foreach (var (key, translation) in translations)
        {
            if (!Registration.Contracts.TryGetValue(key, out var expected))
                throw new ArgumentException(AbstractionsMessages.LocalizationUnknownKey, nameof(translations));
            if (string.IsNullOrWhiteSpace(translation)
                || !FormatItemsMatch(translation, expected.FormatItems)
                || ReadErrorCodes(translation) != expected.ErrorCodes)
                throw new ArgumentException(AbstractionsMessages.LocalizationInvalidFormat(key), nameof(translations));
            additions.Add(key, translation);
        }

        // Publish a whole catalog at once and leave the dictionaries held by current readers alone.
        lock (Registration.Sync)
        {
            var updated = catalogs is null
                ? new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, Dictionary<string, string>>(catalogs, StringComparer.OrdinalIgnoreCase);
            if (updated.TryGetValue(culture.Name, out var existing))
            {
                var merged = new Dictionary<string, string>(existing, StringComparer.Ordinal);
                foreach (var (key, translation) in additions)
                    merged[key] = translation;
                additions = merged;
            }
            updated[culture.Name] = additions;
            Volatile.Write(ref catalogs, updated);
        }
    }

    internal static string? GetString(ResourceManager resources, string group, string name)
    {
        var culture = CultureInfo.CurrentUICulture;
        if (Volatile.Read(ref catalogs) is { } registered)
        {
            string? key = null;
            for (var candidate = culture; candidate.Name.Length != 0; candidate = candidate.Parent)
            {
                if (registered.TryGetValue(candidate.Name, out var texts)
                    && texts.TryGetValue(key ??= group + "." + name, out var translation))
                    return translation;
            }
        }
        return resources.GetString(name, culture);
    }

    private static bool FormatItemsMatch(string translation, string expected)
    {
        try
        {
            _ = CompositeFormat.Parse(translation);
        }
        catch (FormatException)
        {
            return false;
        }

        // CompositeFormat validates the syntax. Preserve every format item, including repeated arguments and modifiers.
        var items = new List<string>();
        var start = 0;
        while ((start = translation.IndexOf('{', start)) >= 0)
        {
            if (translation[start + 1] == '{')
            {
                start += 2;
                continue;
            }
            var end = translation.IndexOf('}', start + 1);
            items.Add(translation[start..(end + 1)]);
            start = end + 1;
        }
        items.Sort(StringComparer.Ordinal);
        return string.Concat(items) == expected;
    }

    private static string ReadErrorCodes(string translation) => string.Concat(Regex.Matches(translation, @"\bSPO[0-9]{4}\b")
        .Select(match => match.Value).Order(StringComparer.Ordinal));

    private static class Registration
    {
        internal static readonly object Sync = new();
        internal static readonly Dictionary<string, (string FormatItems, string ErrorCodes)> Contracts = LoadContracts();

        private static Dictionary<string, (string, string)> LoadContracts()
        {
            using var stream = typeof(SpoLocalization).Assembly.GetManifestResourceStream("Frelis.SPO.Abstractions.Resources.RuntimeMessageKeys.txt")
                ?? throw new InvalidOperationException("Missing runtime message key contract.");
            using var reader = new StreamReader(stream);
            var result = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
            while (reader.ReadLine() is { } line)
            {
                var fields = line.Split('|');
                result.Add(fields[0], (fields[1], fields[2]));
            }
            return result;
        }
    }
}
