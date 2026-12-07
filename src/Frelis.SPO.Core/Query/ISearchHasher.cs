using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Query;

/// <summary>Hashes the constant of a query on a searchable protected field (D-93, card P1.F16.5); implemented by the ObjectSpace, which owns the connection and the key chain.</summary>
/// <remarks>The hash needs the tenant's search key, so it can only be made where keys are: a translation without a hasher refuses the field (SPO1013).</remarks>
internal interface ISearchHasher
{
    /// <summary>
    /// The keyed hash of <paramref name="value"/> for the searchable property <paramref name="propertyName"/> of <paramref name="info"/>, or null when the tenant has no
    /// search key yet (so no row holds a hash, and nothing matches). Never makes a key.
    /// </summary>
    /// <exception cref="ArgumentException">The value is not of the property's type; the message holds no value.</exception>
    byte[]? Hash(EntityInfo info, string propertyName, object value);
}
