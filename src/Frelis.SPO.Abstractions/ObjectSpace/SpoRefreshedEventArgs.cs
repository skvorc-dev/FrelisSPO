using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The arguments of <c>ISpoObjectSpace.Refreshed</c>: what a space-wide refresh found gone.</summary>
/// <remarks>Experimental (D-64, D-79, D-80).</remarks>
public sealed class SpoRefreshedEventArgs : EventArgs
{
    internal SpoRefreshedEventArgs(IReadOnlyList<SPOLiteObject> removed) => Removed = removed;

    /// <summary>The stored objects that left the ObjectSpace because their row was gone or no longer visible; empty when every row was found.</summary>
    /// <remarks>The refresh raises no exception for them. New objects that the refresh discarded are not listed here; <c>ObjectsChanged</c> reports those.</remarks>
    public IReadOnlyList<SPOLiteObject> Removed { get; }
}
