namespace Frelis.SPO.Abstractions.Entities;

/// <summary>
/// The change bits and old values taken off an object when a commit inside a transaction block wrote it (D-86): what had changed
/// since load, kept aside until the block ends.
/// </summary>
/// <remarks>
/// While the block runs, the object's own change bits mean "changed since the block last wrote it", which is what the next commit
/// of the block has to write; this snapshot keeps what "changed since load" means for the application. When the block commits the
/// snapshot is dropped; when it rolls back the snapshot is put back. Allocated only for an object a block writes.
/// </remarks>
internal sealed class SpoChangeSnapshot
{
    private readonly SortedDictionary<int, object?> old = [];

    /// <summary>Whether the slot had changed when the snapshot was taken.</summary>
    public bool IsChanged(int slot) => old.ContainsKey(slot);

    /// <summary>The value the slot had before its first change; meaningful only while <see cref="IsChanged"/>.</summary>
    public object? OldValue(int slot) => old.GetValueOrDefault(slot);

    /// <summary>The changed slots with their old values, in slot order.</summary>
    public IEnumerable<KeyValuePair<int, object?>> Slots => old;

    /// <summary>Records a changed slot; a slot that is already there keeps its older value.</summary>
    public void Keep(int slot, object? oldValue) => old.TryAdd(slot, oldValue);

    /// <summary>Adds the changes of a later snapshot: a slot both have keeps the older value, the one of this snapshot.</summary>
    public void Absorb(SpoChangeSnapshot later)
    {
        foreach (var (slot, value) in later.old)
            old.TryAdd(slot, value);
    }
}
