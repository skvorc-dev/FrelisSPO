using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>Bridges <see cref="SpoKeyValue"/> to the <see cref="Guid"/> members kept for existing callers (D-60).</summary>
internal static class KeyValues
{
    /// <summary>The key's value when it is a single <see cref="Guid"/>; otherwise <see cref="Guid.Empty"/>.</summary>
    public static Guid GuidOf(SpoKeyValue key) => key is { Count: 1 } && key.ValueAt(0) is Guid id ? id : Guid.Empty;
}
