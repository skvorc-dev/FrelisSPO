namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Sets where an overridden lifecycle hook runs (D-78).</summary>
/// <remarks>
/// Put it on an override of a hook of the entity root, such as <c>OnSaving</c>. An override without it runs on
/// <see cref="SpoHookSide.Both"/>. The side is read from the most-derived override at compile time and recorded in the generated
/// metadata (<see cref="EntityMetadata.HookSides"/>), never by reflection at runtime. Experimental (D-64).
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class SpoHookAttribute : Attribute
{
    /// <summary>Creates the attribute.</summary>
    /// <param name="side">Where the hook runs.</param>
    public SpoHookAttribute(SpoHookSide side) => Side = side;

    /// <summary>Where the hook runs.</summary>
    public SpoHookSide Side { get; }

    /// <summary>
    /// On <c>OnSavingServer</c> or <c>OnSavingServerAsync</c> only: the row lock the commit takes on the object's row before the
    /// hook runs (D-86). The default, <see cref="ObjectSpace.SpoLockMode.None"/>, takes none.
    /// </summary>
    /// <remarks>
    /// The commit locks the existing rows of every object it saves whose class asks for it, in a fixed order (table name, then key),
    /// so two commits of the same objects never deadlock on each other; new rows are not locked. A row that is gone, or whose version
    /// is no longer the one the object was read with, fails the commit with the usual concurrency error before any server hook runs.
    /// It is a convenience: <c>GetForUpdate</c> works in a server hook without it. On any other hook, and on a hook that does not
    /// run on the server, the build reports SPO0054. Experimental (D-64).
    /// </remarks>
    public ObjectSpace.SpoLockMode Lock { get; set; }
}
