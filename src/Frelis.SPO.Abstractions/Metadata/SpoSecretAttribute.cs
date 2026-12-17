namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Marks a persistent field as a secret even when its name does not identify it as such (SPO0201).</summary>
/// <remarks>The generator requires export and audit exclusions or a reasoned explicit exemption. Experimental (D-64).</remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoSecretAttribute : Attribute;
