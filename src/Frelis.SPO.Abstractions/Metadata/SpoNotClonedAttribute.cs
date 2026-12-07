namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Leaves a property at its new-object value when its owner is cloned.</summary>
/// <remarks>Applies to stored properties and association ends. The source generator refuses the attribute on a key.</remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoNotClonedAttribute : Attribute;
