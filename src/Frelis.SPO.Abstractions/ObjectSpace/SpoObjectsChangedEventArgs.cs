using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The arguments of <c>ISpoObjectSpace.ObjectsChanged</c>: the set of objects of the ObjectSpace changed.</summary>
/// <remarks>A bound list follows it without a new query. Experimental (D-64, D-79).</remarks>
public sealed class SpoObjectsChangedEventArgs : EventArgs
{
    internal SpoObjectsChangedEventArgs(SpoObjectsChangeKind kind, IReadOnlyList<SPOLiteObject> objects)
    {
        Kind = kind;
        Objects = objects;
    }

    /// <summary>What happened to the objects.</summary>
    public SpoObjectsChangeKind Kind { get; }

    /// <summary>The objects it happened to, in the order of the call that changed them.</summary>
    public IReadOnlyList<SPOLiteObject> Objects { get; }
}
