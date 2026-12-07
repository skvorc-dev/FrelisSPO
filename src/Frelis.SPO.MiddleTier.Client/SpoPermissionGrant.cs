namespace Frelis.SPO.MiddleTier.Client;

/// <summary>
/// Whether an operation on an exposed class is denied, allowed for rows matching a server-side criteria rule, or allowed for every row
/// in a <see cref="SpoPermissionSnapshot"/> (D-178 (3), card P1.F14.16).
/// </summary>
/// <remarks>
/// Experimental (D-64). A hint for the user interface, never a security boundary: the server still decides every request and every row.
/// </remarks>
public enum SpoPermissionGrant
{
    /// <summary>The operation is not granted for this class.</summary>
    Denied = 0,

    /// <summary>The operation is granted for rows matching a server-side criteria rule; the client cannot evaluate criteria and the server decides each row.</summary>
    SomeRows = 1,

    /// <summary>The operation is granted for every row of the class within the caller's tenant and company.</summary>
    AllRows = 2,
}
