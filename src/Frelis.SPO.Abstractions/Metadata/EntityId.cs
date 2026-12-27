using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>A stable, non-empty identifier for a mapped entity type.</summary>
/// <remarks>The identifier remains stable when the entity's CLR name or mapped table name changes.</remarks>
public readonly record struct EntityId
{
    /// <summary>The mapped entity's identifier.</summary>
    public Guid Value { get; }

    /// <summary>Creates an identifier from a non-empty GUID.</summary>
    /// <param name="value">The stable entity identifier.</param>
    /// <exception cref="ArgumentException"><paramref name="value"/> is <see cref="Guid.Empty"/>.</exception>
    public EntityId(Guid value)
    {
        if (value == Guid.Empty)
            throw new ArgumentException(AbstractionsMessages.EntityIdEmpty, nameof(value));
        Value = value;
    }

    /// <summary>Formats the identifier as a hyphenated GUID.</summary>
    public override string ToString() => Value.ToString("D");
}
