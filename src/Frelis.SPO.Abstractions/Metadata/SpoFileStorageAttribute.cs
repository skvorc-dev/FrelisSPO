namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Names the store the content of new files goes to: on a file property, on a class that declares file properties, or on a file class (D-90, card P1.F5d.3).</summary>
/// <remarks>
/// <para>Experimental (D-64). The value is a member of the enum given to <c>UseFileStorage</c>; a value no store is registered for fails when the model is defined.</para>
/// <para>The property wins over the class that declares it, that class over the file's class, and that over the default store. A derived class inherits it.</para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, Inherited = true)]
public sealed class SpoFileStorageAttribute : Attribute
{
    /// <summary>Names the store.</summary>
    /// <param name="store">A member of the application's store enum.</param>
    public SpoFileStorageAttribute(object store) => Store = store;

    /// <summary>The enum member.</summary>
    public object Store { get; }
}
