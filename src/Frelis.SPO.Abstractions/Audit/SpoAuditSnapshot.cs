using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.Audit;

/// <summary>Reconstructed historical state of an entity at a point in time (D-92, card P1.F15.11).</summary>
/// <typeparam name="T">The entity type.</typeparam>
/// <remarks>Experimental (D-64). First scope covers scalar fields and reference keys of one object.</remarks>
public sealed class SpoAuditSnapshot<T> where T : SPOLiteObject
{
    private readonly IReadOnlyDictionary<int, SpoAuditFieldState> byNumber;

    internal SpoAuditSnapshot(
        DateTime asOfUtc,
        SpoKeyValue key,
        IReadOnlyDictionary<string, SpoAuditFieldState> fields,
        IReadOnlyDictionary<int, SpoAuditFieldState> byNumber)
    {
        AsOfUtc = asOfUtc;
        Key = key;
        Fields = fields;
        this.byNumber = byNumber;
    }

    /// <summary>The UTC point in time this snapshot represents.</summary>
    public DateTime AsOfUtc { get; }

    /// <summary>The primary key of the entity.</summary>
    public SpoKeyValue Key { get; }

    /// <summary>Reconstructed field states keyed by current property CLR name.</summary>
    public IReadOnlyDictionary<string, SpoAuditFieldState> Fields { get; }

    /// <summary>Gets the reconstructed state of a field by its current property name, or null if not present.</summary>
    /// <param name="propertyName">The mapped property name.</param>
    public SpoAuditFieldState? GetField(string propertyName) =>
        Fields.TryGetValue(propertyName, out var state) ? state : null;

    /// <summary>Gets the reconstructed state of a field by its stable <c>[SpoField]</c> number, or null if not present.</summary>
    /// <param name="fieldNumber">The stable field number of the property.</param>
    public SpoAuditFieldState? GetFieldByNumber(int fieldNumber) =>
        byNumber.TryGetValue(fieldNumber, out var state) ? state : null;
}
