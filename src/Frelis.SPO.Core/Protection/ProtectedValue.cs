namespace Frelis.SPO.Core.Protection;

/// <summary>
/// A protected value of a boxed row after its bytes were decrypted (D-93, card P1.F16.4): the row holds this in place of the ciphertext, so the sync
/// step that sets the object's properties needs no key. An erased value (its key is destroyed) has <see cref="Erased"/> set and holds the empty value.
/// </summary>
internal sealed class ProtectedValue(object? value, bool erased)
{
    /// <summary>The value, or the empty value of an erased one.</summary>
    public object? Value { get; } = value;

    /// <summary>Whether the key of the value is destroyed.</summary>
    public bool Erased { get; } = erased;
}
