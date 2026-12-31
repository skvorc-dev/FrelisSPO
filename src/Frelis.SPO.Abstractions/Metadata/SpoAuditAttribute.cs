using Frelis.SPO.Abstractions.Audit;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Overrides the model-wide audit level for this entity class, up or down, never below <see cref="SpoAuditLevel.Basic"/> (D-92, card P1.F15.1).</summary>
/// <remarks>Experimental (D-64). Applied to an entity class; the source generator records it on <see cref="EntityMetadata.AuditLevel"/>.</remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class SpoAuditAttribute : Attribute
{
    /// <summary>Sets the audit level for this entity class.</summary>
    /// <param name="level">The audit level for this entity.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="level"/> is not a defined audit level.</exception>
    public SpoAuditAttribute(SpoAuditLevel level)
    {
        if (!Enum.IsDefined(level))
            throw new ArgumentOutOfRangeException(nameof(level));
        Level = level;
    }

    /// <summary>The declared audit level for this entity class.</summary>
    public SpoAuditLevel Level { get; }
}
