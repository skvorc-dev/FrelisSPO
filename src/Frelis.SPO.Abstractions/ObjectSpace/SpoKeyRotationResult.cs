namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>What a rotation of data keys did (D-93, card P1.F16.3b).</summary>
/// <remarks>Counts of values and keys only; never a key, an id of a person or a plain value. Experimental (D-64).</remarks>
public sealed class SpoKeyRotationResult
{
    /// <summary>Creates a result; made by the data layer.</summary>
    /// <param name="keysReplaced">How many active keys were retired and replaced.</param>
    /// <param name="valuesMoved">How many values were encrypted again.</param>
    /// <param name="valuesErased">How many values were left alone because their key is destroyed.</param>
    /// <param name="contendedRetries">How many values were found changed by a concurrent save and looked at again.</param>
    /// <param name="valuesNotMoved">How many values found on a retired key were not moved.</param>
    /// <param name="isComplete">Whether the call looked at every row and moved every value it found.</param>
    internal SpoKeyRotationResult(int keysReplaced, long valuesMoved, long valuesErased, long contendedRetries, long valuesNotMoved, bool isComplete)
    {
        KeysReplaced = keysReplaced;
        ValuesMoved = valuesMoved;
        ValuesErased = valuesErased;
        ContendedRetries = contendedRetries;
        ValuesNotMoved = valuesNotMoved;
        IsComplete = isComplete;
    }

    /// <summary>How many active keys this call retired and replaced by a new one.</summary>
    public int KeysReplaced { get; }

    /// <summary>How many values this call encrypted again under an active key.</summary>
    public long ValuesMoved { get; }

    /// <summary>How many values were left alone because their key is destroyed: they are erased, and nothing can be moved.</summary>
    public long ValuesErased { get; }

    /// <summary>How many times a value was found changed by a concurrent save while it was being moved, and was looked at again.</summary>
    public long ContendedRetries { get; }

    /// <summary>
    /// How many values the call found on a retired key and did not move: a value that kept changing under the saves of others past the retries, or one whose
    /// retired key has no active replacement (its owner is erased). Look at <see cref="ISpoKeyMaintenance.CheckKeysAsync"/> for what is left.
    /// </summary>
    public long ValuesNotMoved { get; }

    /// <summary>True when the call looked at every row of every table and every value it found on a retired key was moved or is erased.</summary>
    public bool IsComplete { get; }
}
