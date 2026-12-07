using System.Collections;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Every personal and confidential field of a model (D-94), as input for a record of processing activities.</summary>
/// <remarks>
/// <para>It lists the fields of <c>[SpoGdpr]</c> and of <c>[SpoPrivacy]</c>: confidential fields are in it too, with <see cref="SpoPersonalDataField.Kind"/> telling
/// them apart. A field a class inherits from a <c>[SpoBaseClass]</c> class is listed once for each concrete class that has it; an abstract class of a hierarchy is
/// not listed. Entities come in model order, fields in field-number order. Plain fields that <c>[SpoExportExclude]</c> removes from exports are not protected fields
/// and are not listed. Experimental (D-64).</para>
/// </remarks>
public sealed class SpoPersonalDataInventory : IReadOnlyList<SpoPersonalDataField>
{
    private readonly SpoPersonalDataField[] fields;

    /// <summary>Creates the inventory; the list is copied.</summary>
    /// <param name="fields">The fields.</param>
    public SpoPersonalDataInventory(IEnumerable<SpoPersonalDataField> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        this.fields = [.. fields];
    }

    /// <inheritdoc />
    public int Count => fields.Length;

    /// <inheritdoc />
    public SpoPersonalDataField this[int index] => fields[index];

    /// <summary>The fields of one entity class, by its class name.</summary>
    /// <param name="entity">The class name.</param>
    /// <returns>The fields in field-number order; empty when the entity has none.</returns>
    public IReadOnlyList<SpoPersonalDataField> Of(string entity) => [.. fields.Where(f => string.Equals(f.Entity, entity, StringComparison.Ordinal))];

    /// <inheritdoc />
    public IEnumerator<SpoPersonalDataField> GetEnumerator() => ((IEnumerable<SpoPersonalDataField>)fields).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
