using System.Globalization;
using System.Resources;
using Frelis.SPO.Abstractions.Localization;

namespace Frelis.SPO.Core.Resources;

/// <summary>Reads the middle-tier wire messages from the embedded <c>WireMessages</c> resources (D-40, D-41, D-164).</summary>
/// <remarks>Messages name a type, a field number or a limit only, never a value.</remarks>
internal static class WireMessages
{
    private static readonly ResourceManager Resources =
        new("Frelis.SPO.Core.Resources.WireMessages", typeof(WireMessages).Assembly);

    internal static string WireValueInvalid(string kind) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(WireValueInvalid)), kind);

    internal static string WireFieldValueInvalid(string kind, int field) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(WireFieldValueInvalid)), kind, field);

    internal static string WireValueUnsupported(string type) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(WireValueUnsupported)), type);

    internal static string WireCompaniesInvalid(int max) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(WireCompaniesInvalid)), max);

    internal static string WireSessionInvalid => Get(nameof(WireSessionInvalid));

    internal static string WireMessageInvalid => Get(nameof(WireMessageInvalid));

    internal static string WireChangeEntryInvalid(int index) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(WireChangeEntryInvalid)), index);

    private static string Get(string name) =>
        SpoLocalization.GetString(Resources, nameof(WireMessages), name)
        ?? throw new InvalidOperationException($"Missing Core resource '{name}'.");
}
