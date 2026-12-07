using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Chooses the storage format of one enum property, overriding the model's enum format (TY-03).</summary>
/// <remarks>
/// The override wins over <c>SpoStorageFormats.Enum</c> for this property only. It applies to an enum property; on any other property,
/// or with a value that is not a defined <see cref="SpoEnumFormat"/>, the source generator reports SPO0039. Every provider can store
/// the text formats, so there is no provider check. A column keeps its name and nullability. This attribute is a small attribute of its
/// own, not an argument of <see cref="SpoColumnAttribute"/>, because it is a storage choice, not a name, and it follows
/// <see cref="SpoPrecisionAttribute"/>, which the generator already reads the same way.
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoEnumFormatAttribute : Attribute
{
    /// <summary>Creates the attribute.</summary>
    /// <param name="format">The format for this property.</param>
    public SpoEnumFormatAttribute(SpoEnumFormat format) => Format = format;

    /// <summary>The format for this property.</summary>
    public SpoEnumFormat Format { get; }
}
