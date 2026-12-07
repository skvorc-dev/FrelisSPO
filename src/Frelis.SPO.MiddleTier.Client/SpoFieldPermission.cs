namespace Frelis.SPO.MiddleTier.Client;

/// <summary>
/// A protected field of an exposed class whose read or write is denied in a <see cref="SpoPermissionSnapshot"/> (D-178 (3), card P1.F14.16).
/// </summary>
/// <remarks>
/// Experimental (D-64). A hint for the user interface, never a security boundary: the server still enforces field access on every read and write.
/// </remarks>
public sealed class SpoFieldPermission
{
    internal SpoFieldPermission(string name, bool readDenied, bool writeDenied)
    {
        Name = name;
        ReadDenied = readDenied;
        WriteDenied = writeDenied;
    }

    /// <summary>The CLR property name of the protected field in the client model.</summary>
    public string Name { get; }

    /// <summary>Whether reading this field is denied (a remote read will throw <c>SPO1169</c>).</summary>
    public bool ReadDenied { get; }

    /// <summary>Whether writing this field is denied (a remote commit touching it will throw <c>SPO1168</c>).</summary>
    public bool WriteDenied { get; }
}
