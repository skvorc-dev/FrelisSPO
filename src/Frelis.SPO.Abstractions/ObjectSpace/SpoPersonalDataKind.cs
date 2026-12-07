namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Which protection a field of the personal-data inventory has (D-93, D-94).</summary>
public enum SpoPersonalDataKind
{
    /// <summary>Personal data (<c>[SpoGdpr]</c>): the value belongs to a data subject and is erased with the person.</summary>
    Personal = 0,

    /// <summary>Confidential data (<c>[SpoPrivacy]</c>): the value belongs to no person and is never part of an export or an erasure.</summary>
    Confidential = 1,
}
