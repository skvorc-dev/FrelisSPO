namespace Frelis.SPO.Core.Protection;

/// <summary>What a key of the key table is for (D-93, card P1.F16.3a). The numbers are stored, and bound into every wrap.</summary>
internal enum KeyKind
{
    /// <summary>The key of one company, under the tenant root; the keys of that company hang under it.</summary>
    Company = 1,

    /// <summary>Confidential values (<c>[SpoPrivacy]</c>).</summary>
    Privacy = 2,

    /// <summary>Personal values that are kept when their person is erased (<c>Retain</c>).</summary>
    Retention = 3,

    /// <summary>Personal values without a data subject, where the model allows them.</summary>
    Unattributed = 4,

    /// <summary>The hashes of searchable fields.</summary>
    Search = 5,

    /// <summary>The personal values of one data subject. Destroying it erases them.</summary>
    Person = 6,

    /// <summary>Tenant-wide credentials for authenticator and recovery verification.</summary>
    Security = 7,
}
