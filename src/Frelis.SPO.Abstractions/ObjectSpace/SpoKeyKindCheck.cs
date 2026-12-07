namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The state of the keys and values of one kind of key (D-93, card P1.F16.3b), one entry of <see cref="SpoKeyCheckReport"/>.</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SpoKeyKindCheck
{
    /// <summary>Creates an entry; made by the data layer.</summary>
    /// <param name="kind">The kind of key.</param>
    /// <param name="activeKeys">How many keys are active.</param>
    /// <param name="retiredKeys">How many keys are retired.</param>
    /// <param name="destroyedKeys">How many keys are destroyed.</param>
    /// <param name="valuesOnActiveKeys">How many values use an active key.</param>
    /// <param name="valuesOnRetiredKeys">How many values use a retired key.</param>
    /// <param name="rowsOnRetiredKeys">How many rows have a value under a retired key.</param>
    /// <param name="valuesOnDestroyedKeys">How many values use a destroyed key.</param>
    internal SpoKeyKindCheck(SpoDataKeyKind kind, long activeKeys, long retiredKeys, long destroyedKeys, long valuesOnActiveKeys, long valuesOnRetiredKeys,
        long rowsOnRetiredKeys, long valuesOnDestroyedKeys)
    {
        Kind = kind;
        ActiveKeys = activeKeys;
        RetiredKeys = retiredKeys;
        DestroyedKeys = destroyedKeys;
        ValuesOnActiveKeys = valuesOnActiveKeys;
        ValuesOnRetiredKeys = valuesOnRetiredKeys;
        RowsOnRetiredKeys = rowsOnRetiredKeys;
        ValuesOnDestroyedKeys = valuesOnDestroyedKeys;
    }

    /// <summary>The kind of key.</summary>
    public SpoDataKeyKind Kind { get; }

    /// <summary>How many keys of the kind are active.</summary>
    public long ActiveKeys { get; }

    /// <summary>How many keys of the kind are retired.</summary>
    public long RetiredKeys { get; }

    /// <summary>How many keys of the kind are destroyed (tombstones).</summary>
    public long DestroyedKeys { get; }

    /// <summary>How many stored values are encrypted under an active key of the kind.</summary>
    public long ValuesOnActiveKeys { get; }

    /// <summary>How many stored values still use a retired key of the kind. A retired key may be destroyed only when this is zero for it.</summary>
    public long ValuesOnRetiredKeys { get; }

    /// <summary>How many rows have at least one value under a retired key of the kind.</summary>
    public long RowsOnRetiredKeys { get; }

    /// <summary>How many stored values are under a destroyed key of the kind: erased values.</summary>
    public long ValuesOnDestroyedKeys { get; }
}
