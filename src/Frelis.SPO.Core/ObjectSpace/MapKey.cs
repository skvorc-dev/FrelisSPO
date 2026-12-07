using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>The key of the identity map (D-96, card P1.F6.A11): the identity of the entity (the root's for a hierarchy) and the row's key.</summary>
internal readonly struct MapKey(string entity, IdKey id) : IEquatable<MapKey>
{
    public string Entity { get; } = entity;

    public IdKey Id { get; } = id;

    /// <summary>The key as a <see cref="SpoKeyValue"/>.</summary>
    public SpoKeyValue Key => Id.ToKeyValue();

    /// <summary>The same lookup written the way it was when the map was keyed by a tuple.</summary>
    public static implicit operator MapKey((string Entity, SpoKeyValue Key) tuple) => new(tuple.Entity, IdKey.From(tuple.Key));

    public bool Equals(MapKey other) => Id.Equals(other.Id) && string.Equals(Entity, other.Entity, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is MapKey other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Entity, Id);
}
