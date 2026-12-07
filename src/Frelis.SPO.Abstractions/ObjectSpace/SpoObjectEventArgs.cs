using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The arguments of the events about one object that only observe: <c>ObjectSaved</c> and <c>ObjectDeleted</c>.</summary>
/// <param name="obj">The object the event is about.</param>
/// <remarks>Experimental (D-64, D-79).</remarks>
public sealed class SpoObjectEventArgs(SPOLiteObject obj) : EventArgs
{
    /// <summary>The object the event is about.</summary>
    public SPOLiteObject Object { get; } = obj ?? throw new ArgumentNullException(nameof(obj));
}
