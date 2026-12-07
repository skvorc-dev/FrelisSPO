using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>What one <c>ExecuteUpdate</c> or <c>ExecuteDelete</c> call is about to do, as a bulk write gate sees it (D-137, card P1.F22.2; experimental, D-64).</summary>
/// <remarks>The gate answers for a set of rows it has not seen: it gets the class, the operation and the fields, never a row or a value.</remarks>
public sealed class SpoBulkChange
{
    internal SpoBulkChange(EntityMetadata type, SpoWriteOperation operation, IReadOnlyList<string> setFields, bool constantsOnly)
    {
        Type = type;
        Operation = operation;
        SetFields = setFields;
        ConstantsOnly = constantsOnly;
    }

    /// <summary>The class whose rows the call changes.</summary>
    public EntityMetadata Type { get; }

    /// <summary><see cref="SpoWriteOperation.Update"/> or <see cref="SpoWriteOperation.Delete"/>.</summary>
    public SpoWriteOperation Operation { get; }

    /// <summary>The CLR names of the fields the call sets; empty for a delete.</summary>
    public IReadOnlyList<string> SetFields { get; }

    /// <summary>Whether every set value is a constant or a captured value (none is worked out from the row).</summary>
    public bool ConstantsOnly { get; }
}
