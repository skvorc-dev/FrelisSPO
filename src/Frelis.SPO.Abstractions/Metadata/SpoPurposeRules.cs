namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>The grammar of a processing purpose (D-94): the key retention policy rows use.</summary>
/// <remarks>
/// ASCII letters, digits and dots, one to 64 characters, no leading, trailing or doubled dot. Compared ordinally; two purposes that differ only by case are
/// refused by the generator and by activation. The generator has its own copy (it targets netstandard2.0); a test keeps both in step.
/// </remarks>
internal static class SpoPurposeRules
{
    /// <summary>The longest purpose.</summary>
    public const int MaxLength = 64;

    /// <summary>Whether the text is a purpose of the grammar.</summary>
    public static bool IsValid(string? purpose)
    {
        if (purpose is null || purpose.Length is 0 or > MaxLength || purpose[0] == '.' || purpose[^1] == '.')
            return false;
        for (var i = 0; i < purpose.Length; i++)
        {
            var c = purpose[i];
            if (c == '.' ? purpose[i - 1] == '.' : !(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'))
                return false;
        }
        return true;
    }
}
