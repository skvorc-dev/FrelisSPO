using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>One reason a nested ObjectSpace could not commit into its parent: the object, the property and the kind (D-82).</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SpoNestedConflict
{
    internal SpoNestedConflict(SPOLiteObject obj, string? propertyName, SpoNestedConflictKind kind)
    {
        Object = obj;
        PropertyName = propertyName;
        Kind = kind;
    }

    /// <summary>The object of the nested ObjectSpace that could not be committed.</summary>
    public SPOLiteObject Object { get; }

    /// <summary>The persistent property the conflict is about; null when it is about the object as a whole.</summary>
    public string? PropertyName { get; }

    /// <summary>Why the object could not be committed.</summary>
    public SpoNestedConflictKind Kind { get; }
}
