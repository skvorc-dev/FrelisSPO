namespace Frelis.SPO.Security;

/// <summary>
/// What one cached permission set was compiled for (card P1.F14.5, D-89, D-149): the tenant, the user, the company, the tenant's security version and, for a
/// built-in user, the user's security stamp; for an external identity the role names that apply to the company, sorted ordinally. Two contexts with the same
/// key hold the same permissions, so they share one entry; a change of the version, the stamp or the role names is a different key, never the old entry.
/// </summary>
/// <param name="Tenant">The tenant's key; the empty key without tenant mode.</param>
/// <param name="User">The user as text: the key of a built-in user, the supplied id of an external identity.</param>
/// <param name="Company">The company the set is for; null without company mode.</param>
/// <param name="Version">The tenant's security version the set was compiled at.</param>
/// <param name="Stamp">The built-in user's security stamp at that time; null for an external identity.</param>
/// <param name="RoleSet">The role names of an external identity for the company, sorted ordinally and joined unambiguously by <see cref="Of"/>; empty for a built-in user.</param>
internal readonly record struct PermissionKey(Guid Tenant, string User, Guid? Company, long Version, Guid? Stamp, string RoleSet)
{
    /// <summary>The role-set part of a key: the names sorted ordinally, each with its length in front, so two different sets never join to the same text.</summary>
    internal static string Of(IEnumerable<string> names)
    {
        var text = new System.Text.StringBuilder();
        foreach (var name in names.Order(StringComparer.Ordinal))
            text.Append(name.Length).Append(':').Append(name);
        return text.ToString();
    }
}
