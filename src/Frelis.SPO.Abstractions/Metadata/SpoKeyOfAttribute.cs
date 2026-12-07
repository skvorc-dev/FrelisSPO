namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Declares a read-only view of the key a reference property stores, for queries and data transfer objects (D-83).</summary>
/// <remarks>
/// The property must be a <c>partial</c> get-only property of the target's key type, nullable when the reference is; the source
/// generator implements it. It has no column of its own and no field number: it reads the reference's column, without loading the
/// target. To change the key, assign the reference. Experimental (D-64).
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoKeyOfAttribute : Attribute
{
    /// <summary>Creates the attribute.</summary>
    /// <param name="reference">The name of the reference property of the same class, usually <c>nameof(Reference)</c>.</param>
    public SpoKeyOfAttribute(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        Reference = reference;
    }

    /// <summary>The name of the reference property, as written.</summary>
    public string Reference { get; }
}
