namespace Frelis.SPO.Security;

/// <summary>The grammar of named operations (card P1.F14.4): at most 128 characters from <c>a-z 0-9 . _ -</c>, and the name that opens the security data to a non-administrator.</summary>
internal static class OperationNames
{
    internal const int MaxLength = 128;

    /// <summary>The named operation that lets a role change security data (but never grant itself an administrative role).</summary>
    internal const string SecurityManage = "security.manage";

    internal static bool IsValid(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxLength)
            return false;
        foreach (var c in name)
            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-'))
                return false;
        return true;
    }

    internal static bool IsManage(string? name) => string.Equals(name, SecurityManage, StringComparison.Ordinal);
}
