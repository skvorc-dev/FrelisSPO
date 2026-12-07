namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The result of a key check of one tenant (D-93, card P1.F16.3b): which keys its stored values use.</summary>
/// <remarks>
/// A check reads the key id in the header of every protected value and decrypts nothing, so it also does not find a value that fails to authenticate. It
/// holds counts and key ids only. Experimental (D-64).
/// </remarks>
public sealed class SpoKeyCheckReport
{
    /// <summary>The longest list of unknown key ids a report holds.</summary>
    public const int MaxUnknownKeyIds = 100;

    /// <summary>Creates a report; made by the data layer.</summary>
    /// <param name="kinds">One entry per kind of key.</param>
    /// <param name="unknownKeyIds">The key ids that values name and no key row holds.</param>
    /// <param name="unknownKeyIdsTruncated">Whether more were found than listed.</param>
    /// <param name="valuesChecked">How many values were looked at.</param>
    internal SpoKeyCheckReport(IReadOnlyList<SpoKeyKindCheck> kinds, IReadOnlyList<Guid> unknownKeyIds, bool unknownKeyIdsTruncated, long valuesChecked)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(unknownKeyIds);
        Kinds = kinds;
        UnknownKeyIds = unknownKeyIds;
        UnknownKeyIdsTruncated = unknownKeyIdsTruncated;
        ValuesChecked = valuesChecked;
    }

    /// <summary>One entry per kind of key, in the order of <see cref="SpoDataKeyKind"/>.</summary>
    public IReadOnlyList<SpoKeyKindCheck> Kinds { get; }

    /// <summary>The ids of keys that stored values name and the tenant's key table does not hold, at most <see cref="MaxUnknownKeyIds"/>. Such a value can never be read.</summary>
    public IReadOnlyList<Guid> UnknownKeyIds { get; }

    /// <summary>True when more unknown key ids were found than the list holds.</summary>
    public bool UnknownKeyIdsTruncated { get; }

    /// <summary>How many stored protected values the check looked at.</summary>
    public long ValuesChecked { get; }

    /// <summary>True when no value uses a retired key and no key id is unknown.</summary>
    public bool IsClean
    {
        get
        {
            if (UnknownKeyIds.Count > 0)
                return false;
            foreach (var kind in Kinds)
                if (kind.ValuesOnRetiredKeys > 0)
                    return false;
            return true;
        }
    }
}
