namespace Frelis.SPO.Core.Protection;

/// <summary>Whether a key of the key table is in use. The numbers are stored.</summary>
internal enum KeyState
{
    /// <summary>New values are written under it; there is at most one per owner and kind.</summary>
    Active = 1,

    /// <summary>Replaced by a newer key; values still written under it can be read.</summary>
    Retired = 2,

    /// <summary>Destroyed: a tombstone without key bytes, which tells an erased value from one under an unknown key.</summary>
    Destroyed = 3,
}

/// <summary>One row of the key table (D-93, card P1.F16.3a), as it was read.</summary>
/// <remarks>A class, not a record: no generated text shows the owner, which names a person.</remarks>
internal sealed class KeyRecord
{
    /// <summary>The key id, a version-7 Guid, which the header of every value under the key names.</summary>
    public required Guid Id { get; init; }

    /// <summary>What the key is for.</summary>
    public required KeyKind Kind { get; init; }

    /// <summary>Whose key it is: empty for the tenant's own, a company id, or a data subject.</summary>
    public required string Owner { get; init; }

    /// <summary>The key it is wrapped under; <see cref="Guid.Empty"/> for the tenant root.</summary>
    public required Guid ParentId { get; init; }

    /// <summary>The wrapped key bytes; null for a destroyed key.</summary>
    public byte[]? Wrapped { get; init; }

    /// <summary>Whether the key is in use.</summary>
    public required KeyState State { get; init; }

    /// <summary>When the key was made, UTC.</summary>
    public required DateTime Created { get; init; }

    /// <summary>When the key was destroyed, UTC; null for a key that was not.</summary>
    public DateTime? DestroyedAt { get; init; }

    /// <summary>Why the key was destroyed; null for a key that was not.</summary>
    public string? Reason { get; init; }
}
