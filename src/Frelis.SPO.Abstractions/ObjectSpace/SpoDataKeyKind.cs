namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The kinds of keys that protect values (D-93, card P1.F16.3b): the ones that can be rotated and that a key check reports on.</summary>
/// <remarks>
/// The company keys above them and the key of searchable hashes are not listed: a company key is rotated with the tenant's root, and the search key is
/// never rotated, since every hash would have to be computed again from the plain value of every row. Experimental (D-64).
/// </remarks>
public enum SpoDataKeyKind
{
    /// <summary>Confidential values (<c>[SpoPrivacy]</c>).</summary>
    Privacy = 1,

    /// <summary>Personal values that are kept when their person is erased (<c>Retain</c>).</summary>
    Retention = 2,

    /// <summary>Personal values without a data subject, where the model allows them.</summary>
    Unattributed = 3,

    /// <summary>The personal values of the data subjects, one key per person.</summary>
    Person = 4,
}
