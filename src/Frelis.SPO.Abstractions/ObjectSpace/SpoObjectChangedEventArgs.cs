using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The arguments of <c>ISpoObjectSpace.ObjectChanged</c>: one real change of a persistent property of a tracked object.</summary>
/// <remarks>
/// Raised after the object's own <c>OnChanged</c> and <c>PropertyChanged</c>; never while the object loads and never for a value
/// FrankenSPO writes itself (stamps, version, generated key). Experimental (D-64, D-79).
/// </remarks>
public sealed class SpoObjectChangedEventArgs : EventArgs
{
    internal SpoObjectChangedEventArgs(SPOLiteObject obj, string propertyName, object? oldValue, object? newValue)
    {
        Object = obj;
        PropertyName = propertyName;
        OldValue = oldValue;
        NewValue = newValue;
    }

    /// <summary>The object that changed.</summary>
    public SPOLiteObject Object { get; }

    /// <summary>The name of the persistent property.</summary>
    public string PropertyName { get; }

    /// <summary>The value before this change (not the value of load: see <c>GetOriginalValue</c> for that).</summary>
    public object? OldValue { get; }

    /// <summary>The value the property has now.</summary>
    public object? NewValue { get; }
}
