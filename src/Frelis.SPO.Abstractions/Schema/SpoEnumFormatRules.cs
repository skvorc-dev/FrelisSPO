namespace Frelis.SPO.Abstractions.Schema;

/// <summary>Rules that hold for every text enum format (TY-03).</summary>
internal static class SpoEnumFormatRules
{
    /// <summary>Whether the format stores the member name as text.</summary>
    internal static bool IsText(this SpoEnumFormat format) => format is SpoEnumFormat.TextCamelCase or SpoEnumFormat.TextPascalCase;
}
