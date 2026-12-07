namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The answer of a field access to one field and operation: granted or denied (D-88, card P1.F10.9; experimental, D-64).</summary>
/// <remarks>The default value is <see cref="Denied"/>, so an answer nobody set fails closed.</remarks>
public enum SpoFieldGrant
{
    /// <summary>The field is not granted: a denied read leaves it out of every select list, a denied write fails the commit.</summary>
    Denied = 0,

    /// <summary>The field is granted.</summary>
    Granted = 1,
}
